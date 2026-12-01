using System.Globalization;
using System.Text.RegularExpressions;
using bBasket.Domain.Nutrition;
using bBasket.Infrastructure.Ai;

namespace bBasket.Infrastructure.NutritionExtraction;

// ---- Sanitized report of one extraction (private to the owner; codes and structure only, never model prose) -------------

public sealed record NutritionExtractionCoverage(int[] Pages, bool Incomplete);

/// <summary>
/// Something the owner should look at: a value or column that was not taken over (with the reason code), or a model
/// warning from the fixed allowlist. <c>PrintedText</c> is the sanitized printed wording of a dropped value.
/// </summary>
public sealed record NutritionExtractionNote(string Code, int? Basis, string? Nutrient, string? Reason, string? PrintedText);

/// <summary>Where a value was read: image index in upload order and a box [x, y, width, height] normalized to 0..1, or null.</summary>
public sealed record NutritionEvidenceRef(int Basis, string Nutrient, int Image, decimal[]? Box, string ReadStatus);

/// <summary>Printed pack weight or volume. It is an observation about the package and never a nutrition basis.</summary>
public sealed record NutritionWeightObservation(string Kind, decimal Value, string Unit, string PrintedText, int Image);

public sealed record NutritionExtractionReport(int Images, NutritionExtractionCoverage Coverage, NutritionExtractionNote[] Notes,
    NutritionEvidenceRef[] Evidence, NutritionWeightObservation[] Weights);

internal sealed record NutritionExtractionMapped(NutritionProfileData Profile, NutritionExtractionReport Report)
{
    public int ValueCount => Profile.Bases.Sum(basis => basis.Values.Length);
}

/// <summary>
/// Maps the model output to the validated draft of T30 without ever inventing a value. Every printed number must be
/// present in the printed text of its row, a row that fails validation is dropped with a reason code (never repaired),
/// null stays null (trace, unknown and absent cells are never zero), and unresolved bases are reported for owner review.
/// </summary>
internal static partial class NutritionExtractionMapper
{
    private static readonly HashSet<string> WarningCodes = new(StringComparer.Ordinal)
        { "NoNutritionTable", "TableCutOff", "LowImageQuality", "MultipleProducts" };

    public static NutritionExtractionMapped Map(AiNutritionExtraction extraction, int imageCount)
    {
        var notes = new List<NutritionExtractionNote>();
        var warnings = extraction.Warnings.Distinct(StringComparer.Ordinal).Where(WarningCodes.Contains).ToArray();
        var multipleProducts = warnings.Contains("MultipleProducts", StringComparer.Ordinal);
        var kept = new List<MappedBasis>();
        var bases = multipleProducts ? [] : extraction.Bases.Select(basis => DescribeBasis(basis, notes)).OfType<ReadBasis>().ToArray();
        foreach (var group in bases.GroupBy(basis => basis.Key, StringComparer.Ordinal))
        {
            if (kept.Count == NutritionValidator.MaxBases)
            {
                notes.Add(new NutritionExtractionNote("DroppedBasis", null, null, "too_many_bases", null));
                continue;
            }
            var mapped = MapBasis(group.First(), group.SelectMany(basis => basis.Nutrients), imageCount);
            if (mapped.Values.Count == 0)
            {
                notes.AddRange(mapped.Notes);
                notes.Add(new NutritionExtractionNote("DroppedBasis", null, null, "no_usable_values", null));
                continue;
            }
            kept.Add(mapped);
        }

        var table = new NutritionDraftInput(null, kept.Select(item => item.Input()).ToArray());
        var validated = NutritionValidator.Validate(table, requireComplete: false);

        // The validator orders the columns; attach evidence and notes to the final position by the stable basis key.
        var position = validated.Profile.Bases.Select((basis, index) => (Key: NutritionValidator.BasisKey(basis), Index: index))
            .ToDictionary(item => item.Key, item => item.Index, StringComparer.Ordinal);
        var evidence = kept.SelectMany(item => item.Evidence.Select(reference => reference with { Basis = position[item.Basis.Key] })).ToArray();
        var located = notes.Concat(kept.SelectMany(item => item.Notes.Select(note => note with { Basis = position[item.Basis.Key] }))).ToList();

        foreach (var warning in warnings)
            located.Add(new NutritionExtractionNote(warning, null, null, null, null));
        var incomplete = extraction.Coverage.Incomplete || multipleProducts ||
            located.Any(note => note.Code is "DroppedBasis" or "DroppedValue" or "PartialRead" or "BasisUncertain");
        if (incomplete) located.Add(new NutritionExtractionNote("IncompleteCoverage", null, null, null, null));

        var pages = extraction.Coverage.Pages.Concat(evidence.Select(reference => reference.Image)).Where(page => page >= 0 && page < imageCount)
            .Distinct().Order().ToArray();
        var weights = multipleProducts ? [] : MapWeights(extraction.Weights, imageCount, located);
        var report = new NutritionExtractionReport(imageCount, new NutritionExtractionCoverage(pages, incomplete),
            located.ToArray(), evidence, weights);
        return new NutritionExtractionMapped(validated.Profile, report);
    }

    private static ReadBasis? DescribeBasis(AiNutritionBasis basis, List<NutritionExtractionNote> notes)
    {
        var quantity = ParseDecimal(basis.BaseQuantity);
        var unit = basis.BaseUnit is null ? null : NutritionValidator.NormalizeUnit(basis.BaseUnit);
        var label = NutritionValidator.SanitizeText(basis.Label, NutritionValidator.MaxLabelLength);
        NutritionBasisKind kind;
        var uncertain = false;
        switch (basis.BasisKind)
        {
            case "Per100g" or "Per100ml" or "Per100gDrained":
                var expected = basis.BasisKind == "Per100ml" ? "ml" : "g";
                var explicitlyDrained = label is not null && DrainedText().IsMatch(label);
                if ((quantity is not null && quantity != 100m) || (basis.BaseUnit is not null && unit != expected) ||
                    label is null || !HasPrintedQuantity(label, 100m, expected) ||
                    (basis.BasisKind == "Per100gDrained" && !explicitlyDrained) || (expected == "ml" && explicitlyDrained))
                {
                    notes.Add(new NutritionExtractionNote("DroppedBasis", null, null, "inconsistent_basis", label));
                    return null;
                }
                kind = expected == "ml" ? NutritionBasisKind.Per100ml
                    : explicitlyDrained ? NutritionBasisKind.Per100gDrained : NutritionBasisKind.Per100g;
                (quantity, unit) = (100m, expected);
                break;
            case "Serving":
                kind = NutritionBasisKind.Portion;
                if (quantity is not (> 0 and <= 10_000m) || decimal.Round(quantity.Value, 6) != quantity ||
                    unit is not ("g" or "ml") || label is null ||
                    !HasPrintedQuantity(label, quantity.Value, unit))
                {
                    uncertain = quantity is not null || unit is not null;
                    (quantity, unit) = (null, null);
                }
                break;
            default:
                notes.Add(new NutritionExtractionNote("DroppedBasis", null, null, "basis_unknown", label));
                return null;
        }
        return new ReadBasis(NutritionValidator.BasisKey(new NutritionBasisData(kind, quantity, unit, label, [])), kind, quantity,
            unit, label, uncertain, basis.Nutrients);
    }

    private static MappedBasis MapBasis(ReadBasis basis, IEnumerable<AiNutritionValue> nutrients, int imageCount)
    {
        var result = new MappedBasis(basis);
        if (basis.Uncertain) result.Notes.Add(new NutritionExtractionNote("BasisUncertain", null, null, null, basis.Label));
        var readings = new List<Reading>();
        foreach (var nutrient in nutrients)
        {
            if (MapValue(nutrient, imageCount, out var dropped) is not { } mapped)
            {
                result.Notes.Add(dropped!);
                continue;
            }
            readings.Add(mapped);
        }

        foreach (var group in readings.GroupBy(reading => reading.Value.Nutrient, StringComparer.Ordinal))
        {
            var readable = group.Where(reading => reading.Value.Qualifier != NutritionQualifier.Unknown).ToArray();
            var candidates = readable.Length == 0 ? group.ToArray() : readable;
            if (candidates.Select(reading => reading.Value).Select(value => (value.Value, value.Bound, value.Unit, value.Qualifier))
                .Distinct().Skip(1).Any())
            {
                result.Notes.Add(new NutritionExtractionNote("DroppedValue", null, group.Key, "duplicate_nutrient", null));
                continue;
            }
            result.Values.Add(candidates[0].Value);
            var evidence = candidates.SelectMany(reading => reading.Evidence)
                .DistinctBy(reference => (reference.Image, reference.ReadStatus,
                    reference.Box is { } box ? (box[0], box[1], box[2], box[3]) : ((decimal, decimal, decimal, decimal)?)null))
                .ToArray();
            if (evidence.All(reference => reference.ReadStatus != "Exact"))
                result.Notes.Add(new NutritionExtractionNote("PartialRead", null, group.Key, null, candidates[0].Value.OriginalText));
            result.Evidence.AddRange(evidence);
        }
        return result;
    }

    private static Reading? MapValue(AiNutritionValue source, int imageCount, out NutritionExtractionNote? dropped)
    {
        var code = source.Code.Trim().ToLowerInvariant();
        var printed = NutritionValidator.SanitizeText(source.RawText, NutritionValidator.MaxTextLength);
        NutritionExtractionNote Drop(string reason) => new("DroppedValue", null, Safe(code), reason, printed);

        var value = ParseDecimal(source.Value);
        var bound = ParseDecimal(source.Bound);
        var qualifier = source.Qualifier;

        // Trace and Unknown carry no number, so the unit is only a formality: use the nutrient's own unit, never a guess of size.
        var unit = source.Unit;
        if (unit is null && qualifier is "Trace" or "Unknown" && NutritionValidator.Nutrients.TryGetValue(code, out var units))
            unit = units[0];

        var readable = source.Evidence.Where(item => item.PageIndex >= 0 && item.PageIndex < imageCount &&
            (qualifier == "Unknown" || item.ReadStatus is "Exact" or "Partial")).ToArray();
        if (readable.Length == 0)
        {
            dropped = Drop("missing_readable_evidence");
            return null;
        }

        // Salt and sodium are different nutrients that sit next to each other: a row that names only the other one is
        // not a reading of this nutrient (never converted, never relabelled).
        var namesSodium = SodiumText().IsMatch(source.RawText);
        var namesSalt = SaltText().IsMatch(source.RawText);
        if ((code == "salt" && namesSodium && !namesSalt) || (code == "sodium" && namesSalt && !namesSodium))
        {
            dropped = Drop("salt_sodium_mismatch");
            return null;
        }

        // A cell with printed content can support only the value and qualifier it shows. A model may provide a
        // location and a complete raw row even when it cannot supply a separate printed-cell string.
        bool Supports(string text) => qualifier switch
        {
            "Exact" => value is { } number && HasPrintedQuantity(text, number, unit, lessThan: false),
            "LessThan" => bound is { } limit && HasPrintedQuantity(text, limit, unit, lessThan: true),
            "Trace" => TraceText().IsMatch(text),
            _ => true
        };
        var supporting = readable.Where(item => Supports(item.PrintedText ?? source.RawText)).ToArray();
        if (!Supports(source.RawText) || supporting.Length == 0)
        {
            dropped = Drop("value_not_in_printed_text");
            return null;
        }

        try
        {
            var single = NutritionValidator.Validate(new NutritionDraftInput(null,
                [new NutritionBasisInput("Per100g", null, null, null, [new NutritionValueInput(code, value, bound, unit, qualifier, source.RawText)])]),
                requireComplete: false);
            var data = single.Profile.Bases[0].Values[0];
            var references = supporting.Select(item => new NutritionEvidenceRef(0, data.Nutrient, item.PageIndex,
                item.Bbox is { Width: > 0, Height: > 0 } area ? [area.X, area.Y, area.Width, area.Height] : null,
                item.ReadStatus)).ToArray();
            dropped = null;
            return new Reading(data, references);
        }
        catch (NutritionValidationException exception)
        {
            dropped = Drop(exception.Code);
            return null;
        }
    }

    // Nutrient codes of the model are only kept in a note when they are known codes: the rest is model prose.
    private static string? Safe(string code) => NutritionValidator.Nutrients.ContainsKey(code) ? code : null;

    private static decimal? ParseDecimal(string? text)
        => text is not null && decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
            ? number : null;

    private static bool HasPrintedQuantity(string text, decimal value, string? unit, bool? lessThan = null)
    {
        var expectedUnit = CanonicalPrintedUnit(unit);
        return PrintedQuantity().Matches(text).Any(match =>
            match.Groups["negative"].Success == false && (lessThan is null || match.Groups["less"].Success == lessThan) &&
            CanonicalPrintedUnit(match.Groups["unit"].Value) == expectedUnit && ReadNumber(match.Groups["number"].Value, value));
    }

    private static bool ReadNumber(string printed, decimal value)
    {
        const NumberStyles style = NumberStyles.AllowDecimalPoint;
        if (decimal.TryParse(printed.Replace(',', '.'), style, CultureInfo.InvariantCulture, out var decimalValue) && decimalValue == value)
            return true;
        if (Grouped().IsMatch(printed))
        {
            var digits = printed.Replace(".", "").Replace(",", "").Replace(" ", "").Replace("\u00a0", "").Replace("\u202f", "");
            return decimal.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var grouped) && grouped == value;
        }
        return false;
    }

    private static string? CanonicalPrintedUnit(string? unit) => unit?.ToLowerInvariant() switch
    {
        "µg" or "μg" or "mcg" => "ug",
        { } name => name,
        _ => null
    };

    private static NutritionWeightObservation[] MapWeights(IEnumerable<AiNutritionWeight> weights, int imageCount, List<NutritionExtractionNote> notes)
    {
        var observations = new List<NutritionWeightObservation>();
        foreach (var weight in weights)
        {
            var text = NutritionValidator.SanitizeText(weight.PrintedText, NutritionValidator.MaxTextLength);
            // Net: an explicit "netto" wording or the EU estimated-quantity mark (℮, often transcribed as a bare "e" after the
            // unit), which by law accompanies the nominal net quantity; never a text that names the drained weight.
            var marked = text is not null && (weight.Kind == "Drained"
                ? DrainedText().IsMatch(text)
                : !DrainedText().IsMatch(text) && (NetText().IsMatch(text) || EstimatedMark().IsMatch(text)));
            if (weight.Image < 0 || weight.Image >= imageCount || ParseDecimal(weight.Value) is not { } quantity || quantity <= 0m ||
                decimal.Round(quantity, 6) != quantity || text is null || !marked ||
                !HasPrintedQuantity(text, quantity, weight.Unit, lessThan: false))
            {
                notes.Add(new NutritionExtractionNote("DroppedWeight", null, null, "weight_not_in_printed_text", text));
                continue;
            }
            observations.Add(new NutritionWeightObservation(weight.Kind, quantity, weight.Unit, text, weight.Image));
        }
        // Overlapping photos of one acquisition show the same printed weight more than once: one package fact, first page kept.
        return observations.DistinctBy(weight => (weight.Kind, weight.Value, weight.Unit)).ToArray();
    }

    [GeneratedRegex(@"(?<![\d.,])(?:(?<less><|meno\s+di|inferiore\s+a|less\s+than)\s*)?(?<negative>[-−]\s*)?(?<number>\d+(?:(?:[.,]\d+)|(?:[ .\u00a0\u202f,]\d{3}))+|\d+)\s*(?<unit>kcal|kj|mcg|[µμu]g|mg|kg|ml|g|l)(?!\p{L})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PrintedQuantity();

    [GeneratedRegex(@"^\d{1,3}(?:[., \u00a0\u202f]\d{3})+$", RegexOptions.CultureInvariant)]
    private static partial Regex Grouped();

    [GeneratedRegex(@"\b(?:tracc\w*|traces?)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex TraceText();

    [GeneratedRegex(@"\b(?:sodi\w*|natri\w*|natrium)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SodiumText();

    [GeneratedRegex(@"\b(?:sale|sali|salt|sel|salz)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SaltText();

    [GeneratedRegex(@"\b(?:sgocciol\w*|drained|égoutt\w*|abgetropft\w*|escurr\w*|escorr\w*)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DrainedText();

    [GeneratedRegex(@"\b(?:nett[oa]|net|netto|net[ot]o)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NetText();

    [GeneratedRegex(@"℮|\d\s*(?:kg|ml|cl|g|l)\s*e(?!\p{L})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex EstimatedMark();

    private sealed record ReadBasis(string Key, NutritionBasisKind Kind, decimal? Quantity, string? Unit, string? Label,
        bool Uncertain, IReadOnlyList<AiNutritionValue> Nutrients);

    private sealed record Reading(NutritionValueData Value, NutritionEvidenceRef[] Evidence);

    private sealed record MappedBasis(ReadBasis Basis)
    {
        public List<NutritionValueData> Values { get; } = [];
        public List<NutritionExtractionNote> Notes { get; } = [];
        public List<NutritionEvidenceRef> Evidence { get; } = [];

        public NutritionBasisInput Input() => new(Basis.Kind.ToString(), Basis.Quantity, Basis.Unit, Basis.Label,
            Values.Select(value => new NutritionValueInput(value.Nutrient, value.Value, value.Bound, value.Unit, value.Qualifier.ToString(),
                value.OriginalText)).ToArray());
    }
}

using System.Globalization;
using System.Text;

namespace bBasket.Domain.Nutrition;

/// <summary>
/// Shared validation of a nutrition table (manual capture, extractor draft, proposal payload): allowlisted nutrients and
/// units, qualifier rules, one entry per nutrient and basis, declared denominators only. Nothing is inferred from general
/// knowledge; plausibility concerns are warnings on the same basis, never errors.
/// Canonical units are g, mg, ug (also accepted as "µg" or "mcg"), kJ and kcal.
/// </summary>
public static class NutritionValidator
{
    public const int MaxBases = 6;
    public const int MaxValuesPerBasis = 60;
    public const int MaxTextLength = 120;
    public const int MaxLabelLength = 80;

    private static readonly string[] Grams = ["g"];
    private static readonly string[] GramsOrMilligrams = ["g", "mg"];
    private static readonly string[] Milligrams = ["mg"];
    private static readonly string[] Micrograms = ["ug"];
    private static readonly string[] MicrogramsOrMilligrams = ["ug", "mg"];

    /// <summary>Allowed nutrients with the units each one may be printed in. Salt and sodium are different nutrients.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Nutrients = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["energy_kj"] = ["kJ"], ["energy_kcal"] = ["kcal"],
        ["fat"] = Grams, ["saturated_fat"] = Grams, ["monounsaturated_fat"] = Grams, ["polyunsaturated_fat"] = Grams, ["trans_fat"] = Grams,
        ["carbohydrate"] = Grams, ["sugars"] = Grams, ["polyols"] = Grams, ["starch"] = Grams,
        ["fibre"] = Grams, ["protein"] = Grams, ["salt"] = Grams, ["sodium"] = GramsOrMilligrams,
        ["vitamin_a"] = MicrogramsOrMilligrams, ["vitamin_d"] = Micrograms, ["vitamin_e"] = Milligrams, ["vitamin_k"] = Micrograms,
        ["vitamin_c"] = GramsOrMilligrams, ["thiamin"] = Milligrams, ["riboflavin"] = Milligrams, ["niacin"] = Milligrams,
        ["vitamin_b6"] = Milligrams, ["folate"] = Micrograms, ["vitamin_b12"] = Micrograms, ["biotin"] = Micrograms,
        ["pantothenic_acid"] = Milligrams,
        ["potassium"] = GramsOrMilligrams, ["calcium"] = GramsOrMilligrams, ["phosphorus"] = GramsOrMilligrams,
        ["magnesium"] = GramsOrMilligrams, ["chloride"] = GramsOrMilligrams, ["iron"] = Milligrams, ["zinc"] = Milligrams,
        ["copper"] = Milligrams, ["manganese"] = Milligrams, ["fluoride"] = Milligrams, ["selenium"] = Micrograms,
        ["iodine"] = Micrograms, ["chromium"] = Micrograms, ["molybdenum"] = Micrograms
    };

    private static readonly (string Child, string Parent)[] Components =
    [
        ("saturated_fat", "fat"), ("monounsaturated_fat", "fat"), ("polyunsaturated_fat", "fat"), ("trans_fat", "fat"),
        ("sugars", "carbohydrate"), ("polyols", "carbohydrate"), ("starch", "carbohydrate")
    ];

    private static readonly string[] Macros = ["fat", "carbohydrate", "protein", "fibre"];

    private const decimal MaxValue = 1_000_000m;

    /// <summary>
    /// Normalizes and validates a table. A draft may be empty or incomplete (<paramref name="requireComplete"/> false);
    /// a table to submit needs at least one basis with at least one value.
    /// </summary>
    public static NutritionValidationResult Validate(NutritionDraftInput? input, bool requireComplete)
    {
        if (input is null) throw new NutritionValidationException("nutrition_required");
        var bases = input.Bases ?? [];
        if (bases.Length == 0 && requireComplete) throw new NutritionValidationException("basis_required");
        if (bases.Length > MaxBases) throw new NutritionValidationException("too_many_bases");

        var normalized = new List<NutritionBasisData>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var basis in bases)
        {
            var data = Basis(basis ?? throw new NutritionValidationException("invalid_basis"), requireComplete);
            if (!seen.Add(BasisKey(data))) throw new NutritionValidationException("duplicate_basis");
            normalized.Add(data);
        }

        // Keep the 100 g columns together, followed by volume and portions.
        var ordered = normalized.OrderBy(basis => basis.Kind switch
            {
                NutritionBasisKind.Per100g => 0,
                NutritionBasisKind.Per100gDrained => 1,
                NutritionBasisKind.Per100ml => 2,
                _ => 3
            })
            .ThenBy(basis => basis.BaseQuantity ?? decimal.MaxValue).ThenBy(basis => basis.BaseUnit, StringComparer.Ordinal)
            .ThenBy(basis => basis.Label, StringComparer.Ordinal).ToArray();
        var warnings = ordered.SelectMany(Warnings).ToArray();
        return new NutritionValidationResult(new NutritionProfileData(input.ValidFrom, ordered), warnings);
    }

    /// <summary>Plausibility concerns of an already normalized table (for example a stored draft).</summary>
    public static NutritionWarning[] Check(NutritionProfileData profile) => profile.Bases.SelectMany(Warnings).ToArray();

    /// <summary>Canonical unit spelling, or null when the text is not a unit.</summary>
    public static string? NormalizeUnit(string? unit)
    {
        var text = unit?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        return text.ToLowerInvariant() switch
        {
            "g" => "g", "mg" => "mg", "ug" or "mcg" or "µg" or "μg" => "ug", "kj" => "kJ", "kcal" => "kcal", "ml" => "ml",
            _ => null
        };
    }

    /// <summary>Printed text kept for the audit trail: no control characters, collapsed spaces, bounded length.</summary>
    public static string? SanitizeText(string? text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var builder = new StringBuilder(text.Length);
        var space = false;
        foreach (var character in text.Trim())
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character))
            {
                space = builder.Length > 0;
                continue;
            }
            if (space) builder.Append(' ');
            space = false;
            builder.Append(character);
            if (builder.Length >= maxLength) break;
        }
        return builder.Length == 0 ? null : builder.ToString();
    }

    public static string BasisKey(NutritionBasisData basis) => basis.Kind switch
    {
        NutritionBasisKind.Portion => string.Create(CultureInfo.InvariantCulture,
            $"Portion|{basis.BaseQuantity?.ToString("0.######", CultureInfo.InvariantCulture)}|{basis.BaseUnit}|{basis.Label?.ToLowerInvariant()}"),
        _ => basis.Kind.ToString()
    };

    private static string Describe(NutritionBasisData basis) => basis.Kind switch
    {
        NutritionBasisKind.Portion => basis.BaseQuantity is { } quantity
            ? string.Create(CultureInfo.InvariantCulture, $"Portion {quantity:0.######} {basis.BaseUnit}")
            : "Portion" + (basis.Label is null ? "" : $" {basis.Label}"),
        _ => basis.Kind.ToString()
    };

    private static NutritionBasisData Basis(NutritionBasisInput input, bool requireComplete)
    {
        if (!Enum.TryParse<NutritionBasisKind>(input.Kind, false, out var kind) || !Enum.IsDefined(kind))
            throw new NutritionValidationException("invalid_basis_kind");
        var unit = input.BaseUnit is null ? null : NormalizeUnit(input.BaseUnit);
        if (input.BaseUnit is not null && unit is not ("g" or "ml")) throw new NutritionValidationException("invalid_basis_unit");

        decimal? quantity = input.BaseQuantity;
        switch (kind)
        {
            case NutritionBasisKind.Per100g or NutritionBasisKind.Per100ml or NutritionBasisKind.Per100gDrained:
                var expectedUnit = kind == NutritionBasisKind.Per100ml ? "ml" : "g";
                if ((quantity is not null && quantity != 100m) || (unit is not null && unit != expectedUnit))
                    throw new NutritionValidationException("invalid_basis_quantity");
                (quantity, unit) = (100m, expectedUnit);
                break;
            default:
                // The denominator of a portion is declared or absent; both fields travel together.
                if ((quantity is null) != (unit is null)) throw new NutritionValidationException("invalid_basis_quantity");
                if (quantity is <= 0 or > 10_000m) throw new NutritionValidationException("invalid_basis_quantity");
                if (quantity is { } value && decimal.Round(value, 6) != value) throw new NutritionValidationException("invalid_basis_quantity");
                break;
        }

        var label = SanitizeText(input.Label, MaxLabelLength);
        var rawValues = input.Values ?? [];
        if (rawValues.Length == 0 && requireComplete) throw new NutritionValidationException("values_required");
        if (rawValues.Length > MaxValuesPerBasis) throw new NutritionValidationException("too_many_values");

        var values = new List<NutritionValueData>();
        var nutrients = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in rawValues)
        {
            var value = Value(raw ?? throw new NutritionValidationException("invalid_value"));
            if (!nutrients.Add(value.Nutrient)) throw new NutritionValidationException("duplicate_nutrient");
            values.Add(value);
        }
        return new NutritionBasisData(kind, quantity, unit, label, values.OrderBy(value => value.Nutrient, StringComparer.Ordinal).ToArray());
    }

    private static NutritionValueData Value(NutritionValueInput input)
    {
        var code = input.Nutrient?.Trim().ToLowerInvariant();
        if (code is null || !Nutrients.TryGetValue(code, out var allowedUnits)) throw new NutritionValidationException("unknown_nutrient");
        if (input.Unit is null) throw new NutritionValidationException("unit_required");
        var unit = NormalizeUnit(input.Unit);
        if (unit is null || !allowedUnits.Contains(unit)) throw new NutritionValidationException("invalid_unit");

        // Omitting the qualifier means an ordinary printed number; any other reading must be stated.
        var qualifier = NutritionQualifier.Exact;
        if (input.Qualifier is not null &&
            (!Enum.TryParse(input.Qualifier, false, out qualifier) || !Enum.IsDefined(qualifier)))
            throw new NutritionValidationException("invalid_qualifier");

        if (input.Value < 0 || input.Bound < 0) throw new NutritionValidationException("negative_value");
        if (input.Value > MaxValue || input.Bound > MaxValue) throw new NutritionValidationException("value_out_of_range");
        if (input.Value is { } number && decimal.Round(number, 6) != number || input.Bound is { } bound && decimal.Round(bound, 6) != bound)
            throw new NutritionValidationException("value_precision");

        switch (qualifier)
        {
            case NutritionQualifier.Exact:
                if (input.Value is null) throw new NutritionValidationException("value_required");
                if (input.Bound is not null) throw new NutritionValidationException("bound_not_allowed");
                break;
            case NutritionQualifier.LessThan:
                if (input.Bound is not { } limit || limit <= 0) throw new NutritionValidationException("bound_required");
                if (input.Value is not null) throw new NutritionValidationException("value_not_allowed");
                break;
            default:
                // Trace and Unknown carry no number: a missing value is never turned into zero.
                if (input.Value is not null || input.Bound is not null) throw new NutritionValidationException("value_not_allowed");
                break;
        }
        return new NutritionValueData(code, input.Value, input.Bound, unit, qualifier, SanitizeText(input.OriginalText, MaxTextLength));
    }

    // ---- Plausibility (same basis only) -----------------------------------------------------------------------

    private static IEnumerable<NutritionWarning> Warnings(NutritionBasisData basis)
    {
        var grams = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var value in basis.Values)
        {
            if (value is { Qualifier: NutritionQualifier.Exact, Value: { } amount } && ToGrams(amount, value.Unit) is { } converted)
                grams[value.Nutrient] = converted;
        }
        var label = Describe(basis);
        foreach (var (child, parent) in Components)
        {
            if (grams.TryGetValue(child, out var part) && grams.TryGetValue(parent, out var whole) && part > whole + Tolerance(whole))
                yield return new NutritionWarning("exceeds_parent", label, child);
        }
        // A declared mass denominator bounds the sum of the macronutrients printed on that same column.
        if (basis.BaseUnit == "g" && basis.BaseQuantity is { } baseQuantity)
        {
            var total = Macros.Where(grams.ContainsKey).Sum(macro => grams[macro]);
            if (total > baseQuantity + Tolerance(baseQuantity)) yield return new NutritionWarning("macros_exceed_basis", label, "basis");
        }
    }

    /// <summary>Labels round to 0.1 g (and to whole grams on larger values): allow that much, or 5% of the whole.</summary>
    private static decimal Tolerance(decimal whole) => Math.Max(0.1m, whole * 0.05m);

    private static decimal? ToGrams(decimal value, string unit) => unit switch
    {
        "g" => value, "mg" => value / 1_000m, "ug" => value / 1_000_000m, _ => null
    };
}

/// <summary>
/// Conversion between two columns of the same table, only when both denominators are declared in the same unit
/// (g with g, ml with ml). Mass and volume are never converted into each other and nothing is stored twice.
/// </summary>
public static class NutritionConversion
{
    /// <summary>Factor that turns a value of <paramref name="from"/> into the same quantity per <paramref name="to"/>, or null.</summary>
    public static decimal? ScaleFactor(NutritionBasisData from, NutritionBasisData to)
        => (from.Kind == to.Kind || (from.Kind != NutritionBasisKind.Per100gDrained && to.Kind != NutritionBasisKind.Per100gDrained)) &&
           from.BaseQuantity is > 0 and { } source && to.BaseQuantity is { } target &&
           from.BaseUnit is { } sourceUnit && sourceUnit == to.BaseUnit
            ? target / source
            : null;
}

using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using bBasket.Infrastructure.Ai;
using Json.Schema;

namespace bBasket.Infrastructure.Extraction;

/// <summary>
/// Reads the generalist transcription contract <c>receipt-layout-json-v1</c> (cloud VLMs) into the same
/// <see cref="AiReceiptLayout"/> the native reader produces, so every downstream stage is unchanged.
/// Whitespace is collapsed like the native reader. A row with cells has the native canonical text (non-empty cells joined by
/// one space, ADR-36): the model's own text of the row, when it differs, is kept as <see cref="AiLayoutLine.TranscriberText"/>
/// and a disagreement with the cells becomes an <see cref="AiEvidenceConflict"/> (an amount only in the text also marks the
/// layout incomplete). A row without non-empty cells is its printed text. A box uses the native convention
/// (<see cref="ReceiptLayoutReader.BoxOf"/>) but is always <see cref="AiBoxQuality.Estimated"/>: a cloud model's
/// coordinates are never a verified detection, so the deterministic refiner may still snap them to the printed band.
/// An invalid box (min not below max) is a null box, never a failure.
/// </summary>
internal static class ReceiptLayoutJsonReader
{
    internal const string Version = "receipt-layout-json-v1";
    private const int MaxLines = 400;
    private const int MaxLineLength = 512;
    private const int CoordinateTolerance = 1005;
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.CultureInvariant);
    private static readonly Lazy<JsonSchema> Validator = new(() => JsonSchema.FromText(SchemaText()));

    internal static string SchemaText()
    {
        using var stream = typeof(ReceiptLayoutJsonReader).Assembly.GetManifestResourceStream($"bBasket.Infrastructure.Ai.Schemas.{Version}.json")
                           ?? throw new InvalidOperationException("Missing AI contract resource.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static AiResult<AiReceiptLayout> Parse(string text)
    {
        try
        {
            using var json = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var evaluation = Validator.Value.Evaluate(json.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
            if (!evaluation.IsValid) return AiResult<AiReceiptLayout>.Fail(new AiFailure(AiFailureCode.InvalidSchema));
            var lines = new List<AiLayoutLine>();
            var incomplete = json.RootElement.GetProperty("incomplete").GetBoolean();
            foreach (var item in json.RootElement.GetProperty("lines").EnumerateArray())
            {
                var line = ToLine(item);
                if (line is null) continue;
                if (line.Text.Length > MaxLineLength || line.Text.Any(char.IsControl) || line.TranscriberText?.Any(char.IsControl) == true ||
                    lines.Count == MaxLines)
                    return AiResult<AiReceiptLayout>.Fail(new AiFailure(AiFailureCode.ContextLimit));
                // An amount the model wrote only in its text of the row is printed evidence the cells do not hold: kept as a
                // conflict, never chosen, and the layout is incomplete.
                incomplete |= line.Conflicts?.Any(conflict => conflict.Code == AiEvidenceConflictCodes.AmountOnlyInText) == true;
                lines.Add(line);
            }
            return lines.Count == 0 ? AiResult<AiReceiptLayout>.Fail(new AiFailure(AiFailureCode.MalformedOutput))
                : AiResult<AiReceiptLayout>.Success(new AiReceiptLayout(lines, incomplete));
        }
        catch (JsonException)
        {
            return AiResult<AiReceiptLayout>.Fail(new AiFailure(AiFailureCode.MalformedOutput));
        }
    }

    private static AiLayoutLine? ToLine(JsonElement item)
    {
        var role = Enum.Parse<AiLayoutRole>(item.GetProperty("role").GetString()!);
        var printed = Normalize(item.GetProperty("text").GetString()!);
        var box = Box(item.GetProperty("bbox"));
        var cells = item.GetProperty("cells") is { ValueKind: JsonValueKind.Array } array
            ? array.EnumerateArray().Select(cell => Normalize(cell.GetString()!)).ToArray() : null;
        // No printed cell (none given, or all empty): a plain printed line, its text as printed.
        if (cells is null || cells.All(cell => cell.Length == 0))
            return printed.Length == 0 ? null : new AiLayoutLine(printed, box, AiBoxQuality.Estimated);
        // Canonical text: the non-empty cells joined by one space, exactly as the native reader, whatever the role (a Text row
        // with cells keeps its role and its cells). The model's own text, when different, is kept as an alternative reading
        // and compared with the cells: a disagreement is an explicit conflict, never resolved by choosing one of them.
        var text = string.Join(' ', cells.Where(cell => cell.Length > 0));
        var transcriber = printed.Length == 0 || printed == text ? null : printed;
        var conflict = transcriber is null ? null : ReceiptEvidence.TextConflict(transcriber, text);
        return new AiLayoutLine(text, box, AiBoxQuality.Estimated, role, cells, transcriber,
            Conflicts: conflict is null ? null : [conflict]);
    }

    private static string Normalize(string value) => Whitespace.Replace(value, " ").Trim();

    private static AiBoundingBox? Box(JsonElement bbox)
    {
        if (bbox.ValueKind != JsonValueKind.Array) return null;
        var corner = bbox.EnumerateArray().Select(value => value.GetInt32()).ToArray();
        if (corner.Any(value => value > CoordinateTolerance)) return null;
        for (var index = 0; index < corner.Length; index++) corner[index] = Math.Min(corner[index], 1000);
        return corner[0] < corner[2] && corner[1] < corner[3] ? ReceiptLayoutReader.BoxOf(corner) : null;
    }
}

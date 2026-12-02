using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using bBasket.Infrastructure.Ai;
using Json.Schema;

namespace bBasket.Infrastructure.Extraction;

/// <summary>
/// Reads the generalist transcription contract <c>receipt-layout-json-v1</c> (cloud VLMs) into the same
/// <see cref="AiReceiptLayout"/> the native reader produces, so every downstream stage is unchanged.
/// Text is kept as printed (whitespace collapsed like the native reader). A box uses the native convention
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
            foreach (var item in json.RootElement.GetProperty("lines").EnumerateArray())
            {
                var line = ToLine(item);
                if (line is null) continue;
                if (line.Text.Length > MaxLineLength || line.Text.Any(char.IsControl) || lines.Count == MaxLines)
                    return AiResult<AiReceiptLayout>.Fail(new AiFailure(AiFailureCode.ContextLimit));
                lines.Add(line);
            }
            return lines.Count == 0 ? AiResult<AiReceiptLayout>.Fail(new AiFailure(AiFailureCode.MalformedOutput))
                : AiResult<AiReceiptLayout>.Success(new AiReceiptLayout(lines, json.RootElement.GetProperty("incomplete").GetBoolean()));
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
        string[]? cells = null;
        if (role != AiLayoutRole.Text && item.GetProperty("cells") is { ValueKind: JsonValueKind.Array } array)
            cells = array.EnumerateArray().Select(cell => Normalize(cell.GetString()!)).ToArray();
        string text;
        if (cells is { Length: > 0 })
        {
            // Same text as the native reader (non-empty cells, one space) unless the model printed something else.
            var joined = string.Join(' ', cells.Where(cell => cell.Length > 0));
            text = joined == printed || printed.Length == 0 ? joined : printed;
        }
        else
        {
            cells = null;
            text = printed;
            role = AiLayoutRole.Text;
        }
        if (text.Length == 0) return null;
        return new AiLayoutLine(text, Box(item.GetProperty("bbox")), AiBoxQuality.Estimated, role, cells);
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

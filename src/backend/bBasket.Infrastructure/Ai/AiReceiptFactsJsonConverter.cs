using System.Text.Json;
using System.Text.Json.Serialization;

namespace bBasket.Infrastructure.Ai;

/// <summary>
/// Reads the facts of an interpreter answer. v5: an object with one key per fact (merchant, legalName, vatNumber, address, date,
/// time, number, currency, total), each an object {refs, token} or null. v3/v4: an array of {kind, refs, token}. Both become the
/// same list; a null fact is simply absent. The schema (not this converter) decides which shape a contract accepts.
/// </summary>
internal sealed class AiReceiptFactsJsonConverter : JsonConverter<IReadOnlyList<AiReceiptFactRef>>
{
    public override IReadOnlyList<AiReceiptFactRef>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        var facts = new List<AiReceiptFactRef>();
        switch (root.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in root.EnumerateArray())
                    facts.Add(Read(item, item.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String
                        ? kind.GetString()! : throw new JsonException("A fact needs a kind.")));
                break;
            case JsonValueKind.Object:
                foreach (var property in root.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Null) continue;
                    facts.Add(Read(property.Value, char.ToUpperInvariant(property.Name[0]) + property.Name[1..]));
                }
                break;
            default:
                throw new JsonException("Facts must be an object or an array.");
        }
        return facts;
    }

    private static AiReceiptFactRef Read(JsonElement fact, string kind)
    {
        if (fact.ValueKind != JsonValueKind.Object || !fact.TryGetProperty("refs", out var refs) || refs.ValueKind != JsonValueKind.Array)
            throw new JsonException("A fact needs refs.");
        var token = fact.TryGetProperty("token", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return new AiReceiptFactRef(kind, refs.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String
            ? item.GetString()! : throw new JsonException("A ref must be a string.")).ToArray(), token);
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<AiReceiptFactRef> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var fact in value)
        {
            writer.WriteStartObject();
            writer.WriteString("kind", fact.Kind);
            writer.WritePropertyName("refs");
            JsonSerializer.Serialize(writer, fact.Refs, options);
            writer.WriteString("token", fact.Token);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }
}

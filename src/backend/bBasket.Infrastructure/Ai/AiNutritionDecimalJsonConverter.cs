using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace bBasket.Infrastructure.Ai;

/// <summary>Reads either provider scalar representation without rounding or inferring the printed value.</summary>
internal sealed class AiNutritionDecimalJsonConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString()!,
            JsonTokenType.Number when reader.TryGetDecimal(out var number) => number.ToString(CultureInfo.InvariantCulture),
            _ => throw new JsonException("A nutrition amount must be a decimal number or a decimal string.")
        };

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
        => writer.WriteStringValue(value);
}

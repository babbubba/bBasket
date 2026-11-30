using System.Text.Json;
using System.Text.Json.Serialization;

namespace bBasket.Infrastructure.Ai;

/// <summary>
/// Provider boundary: models emit <c>bbox_2d</c> as [left, top, right, bottom] integers on a 0..1000 grid.
/// The canonical application format is a box normalized to 0..1. Degenerate or inverted boxes are mapped to a
/// zero-size box so that downstream geometry checks reject them and surface a warning instead of inventing evidence.
/// </summary>
internal sealed class AiBoundingBoxJsonConverter : JsonConverter<AiBoundingBox>
{
    private const decimal Grid = 1000m;

    public override AiBoundingBox? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("Bounding box must be a bbox_2d array.");
        Span<int> corner = stackalloc int[4];
        for (var index = 0; index < 4; index++)
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out corner[index]))
                throw new JsonException("Bounding box coordinates must be integers.");
        }
        if (!reader.Read() || reader.TokenType != JsonTokenType.EndArray) throw new JsonException("Bounding box must have four coordinates.");
        if (corner[0] < 0 || corner[1] < 0 || corner[2] > Grid || corner[3] > Grid || corner[2] <= corner[0] || corner[3] <= corner[1])
            return new AiBoundingBox(0, 0, 0, 0);
        return new AiBoundingBox(corner[0] / Grid, corner[1] / Grid, (corner[2] - corner[0]) / Grid, (corner[3] - corner[1]) / Grid);
    }

    public override void Write(Utf8JsonWriter writer, AiBoundingBox value, JsonSerializerOptions options)
        => throw new NotSupportedException("Provider output is read-only; canonical boxes are serialized by the application.");
}

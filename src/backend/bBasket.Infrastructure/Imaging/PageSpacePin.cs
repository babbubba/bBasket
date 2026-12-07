using System.Text.Json;
using System.Text.Json.Serialization;

namespace bBasket.Infrastructure.Imaging;

/// <summary>
/// G4c (ADR-37, review M1): the page space one page of an extraction job is read in, fixed once per job before its first segment
/// and reused by every attempt. Without it an attempt could plan on the derivative (normalizer unavailable, switch off) and the
/// next on the normalized page, so the checkpoints of the first would no longer match the plan and their segments would be lost.
/// <see cref="GeometryVersion"/> and <see cref="NormalizedSha256"/> are both set for a page read on its normalized derivative
/// (that exact object of that geometry version), both null for a page read on its current derivative.
/// </summary>
public sealed record PageSpacePin(int PageIndex, string DerivedSha256, string? GeometryVersion = null, string? NormalizedSha256 = null)
{
    [JsonIgnore]
    public bool Normalized => GeometryVersion is not null && NormalizedSha256 is not null;

    public static PageSpacePin For(TranscriptionPage page) => new(page.Image.PageIndex, page.Image.Data.DerivedSha256,
        page.Normalized ? page.GeometryVersion ?? PageGeometry.CurrentVersion : null, page.Normalized ? page.Source.DerivedSha256 : null);

    public static string Serialize(IEnumerable<PageSpacePin> pins) => JsonSerializer.Serialize(pins.ToArray(), JsonSerializerOptions.Web);

    /// <summary>The stored pins; null when the text is not a valid pin list (the caller then reads every page on its derivative).</summary>
    public static IReadOnlyList<PageSpacePin>? Parse(string json)
    {
        try
        {
            var pins = JsonSerializer.Deserialize<PageSpacePin[]>(json, JsonSerializerOptions.Web);
            return pins is not null && pins.All(pin => pin is { DerivedSha256: { Length: > 0 } } &&
                (pin.GeometryVersion is null) == (pin.NormalizedSha256 is null)) ? pins : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

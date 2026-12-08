using bBasket.Infrastructure.Imaging;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

/// <summary>
/// Contract C (G4): the normalized derivative of a page, present only when its geometry is Applied (and normalization is
/// enabled). Href is served by the same authorized storage group as the original. The matrices are 3×3 row-major in unit
/// coordinates: <see cref="ToDerivative"/> maps (u, v) ∈ [0,1]² of the normalized image to (u', v') ∈ [0,1]² of the current
/// derivative, which is the original as displayed with its EXIF orientation; <see cref="FromDerivative"/> is the inverse.
/// Apply as (x, y, w) = M·(u, v, 1), point = (x/w, y/w). Evidence boxes (<c>originalBox</c>) keep their meaning and are
/// never in normalized space: on the normalized image they are drawn as quads through <see cref="FromDerivative"/>.
/// </summary>
internal sealed record ReceiptNormalizedImageView(string Href, string GeometryVersion, double[] ToDerivative, double[] FromDerivative,
    int Width, int Height);

internal static class ReceiptNormalizedImages
{
    internal static string Href(Guid imageId) => $"/api/v1/receipt-images/{imageId}/normalized";

    /// <summary>Adds the normalized view to every image whose current derivative has an Applied geometry of the current version.</summary>
    internal static async Task<ReceiptImageView[]> AttachAsync(BasketDbContext db, ReceiptNormalizationOptions? options,
        IReadOnlyList<(ReceiptImageView View, string DerivedSha256)> images, CancellationToken ct)
    {
        if (images.Count == 0 || options is not { Enabled: true }) return images.Select(image => image.View).ToArray();
        var hashes = images.Select(image => image.DerivedSha256).Distinct().ToArray();
        var applied = (await db.ReceiptPageGeometries.AsNoTracking().Where(row => hashes.Contains(row.DerivedSha256) &&
                row.GeometryVersion == PageGeometry.CurrentVersion && row.Status == PageGeometryStatus.Applied).ToArrayAsync(ct))
            .ToDictionary(row => row.DerivedSha256, StringComparer.Ordinal);
        return images.Select(image => applied.TryGetValue(image.DerivedSha256, out var row) && View(image.View.Id, row) is { } view
            ? image.View with { Normalized = view } : image.View).ToArray();
    }

    /// <summary>
    /// The view of one row; null for a row that cannot be used (G4c, review L6: a corrupt geometry row hides the normalized page of
    /// that image, the UI shows the original, and the rest of the response is unaffected).
    /// </summary>
    internal static ReceiptNormalizedImageView? View(Guid imageId, ReceiptPageGeometryRecord row)
    {
        if (!ReceiptPageNormalizer.Usable(row)) return null;
        try
        {
            var unit = Homography.Scale(row.NormalizedWidth!.Value, row.NormalizedHeight!.Value).Then(Homography.FromArray(row.ToDerivative!))
                .Then(Homography.Scale(1.0 / row.DerivativeWidth, 1.0 / row.DerivativeHeight));
            var (to, from) = (Round(unit.ToArray()), Round(unit.Inverse().ToArray()));
            return to.Concat(from).All(double.IsFinite)
                ? new ReceiptNormalizedImageView(Href(imageId), row.GeometryVersion, to, from, row.NormalizedWidth.Value, row.NormalizedHeight.Value)
                : null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ArithmeticException)
        {
            return null;
        }
    }

    /// <summary>Twelve significant digits: far below a pixel at any supported size, and stable in JSON.</summary>
    private static double[] Round(double[] values) => values.Select(value => double.Parse(value.ToString("G12",
        System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
}

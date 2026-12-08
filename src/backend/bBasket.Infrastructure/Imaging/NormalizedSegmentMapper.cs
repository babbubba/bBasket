using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;

namespace bBasket.Infrastructure.Imaging;

/// <summary>
/// Brings what was read on a normalized page back into the space of the current derivative before anything is stored
/// (contract C, G4 choice): every persisted box keeps today's meaning (fractions of the derivative, mapped to the original by
/// the EXIF origin), so the review, the mapper and every receipt processed before G4 are unchanged, and a box read on the
/// normalized image can never be drawn unconverted on the original. Boxes are mapped through the inverse homography as the
/// enclosing rectangle of the mapped corners. Refinement and the spatial association rules already ran on the normalized
/// image, inside the extractor, where rows are straight.
/// </summary>
public static class NormalizedSegmentMapper
{
    /// <summary>Decimal places of the mapped box fractions (outward rounding: the box only grows).</summary>
    private const int Decimals = 6;

    /// <summary>
    /// The derivative band that contains a full-width segment of the normalized page: the vertical extent of its mapped
    /// rectangle, clamped to the derivative. Same page, segment index and EXIF origin; page height = derivative height.
    /// </summary>
    public static ReceiptSegmentGeometry DerivativeBand(ReceiptSegmentGeometry normalized, int normalizedWidth,
        int derivativeWidth, int derivativeHeight, Homography toDerivative)
    {
        var corners = new (double X, double Y)[]
        {
            (0, normalized.Top), (normalizedWidth, normalized.Top),
            (normalizedWidth, normalized.Top + normalized.Height), (0, normalized.Top + normalized.Height)
        }.Select(point => toDerivative.Map(point.X, point.Y)).ToArray();
        var top = (int)Math.Clamp(Math.Floor(corners.Min(point => point.Y)), 0, derivativeHeight - 1);
        var bottom = (int)Math.Clamp(Math.Ceiling(corners.Max(point => point.Y)), top + 1, derivativeHeight);
        return new ReceiptSegmentGeometry(normalized.PageIndex, normalized.SegmentIndex, derivativeHeight, top, bottom - top,
            normalized.EncodedOrigin);
    }

    /// <summary>
    /// A box in fractions of the normalized segment image → a box in fractions of the derivative <paramref name="band"/>
    /// (null when it falls outside the photographed frame, e.g. on the white padding of the normalized page).
    /// </summary>
    public static AiBoundingBox? ToBand(AiBoundingBox? box, ReceiptSegmentGeometry normalized, int normalizedWidth,
        ReceiptSegmentGeometry band, int derivativeWidth, Homography toDerivative)
    {
        if (box is null) return null;
        double left = (double)box.X * normalizedWidth, right = (double)(box.X + box.Width) * normalizedWidth;
        double top = normalized.Top + (double)box.Y * normalized.Height;
        double bottom = normalized.Top + (double)(box.Y + box.Height) * normalized.Height;
        var mapped = new[] { (left, top), (right, top), (right, bottom), (left, bottom) }
            .Select(point => toDerivative.Map(point.Item1, point.Item2)).ToArray();
        var x0 = Math.Clamp(mapped.Min(point => point.X), 0, derivativeWidth);
        var x1 = Math.Clamp(mapped.Max(point => point.X), 0, derivativeWidth);
        var y0 = Math.Clamp(mapped.Min(point => point.Y), band.Top, band.Top + band.Height);
        var y1 = Math.Clamp(mapped.Max(point => point.Y), band.Top, band.Top + band.Height);
        if (x1 - x0 <= 0 || y1 - y0 <= 0) return null;
        var fx0 = Floor(x0 / derivativeWidth);
        var fx1 = Math.Min(1m, Ceiling(x1 / derivativeWidth));
        var fy0 = Floor((y0 - band.Top) / band.Height);
        var fy1 = Math.Min(1m, Ceiling((y1 - band.Top) / band.Height));
        return fx1 > fx0 && fy1 > fy0 ? new AiBoundingBox(fx0, fy0, fx1 - fx0, fy1 - fy0) : null;
    }

    /// <summary>
    /// The exact box read on a normalized segment, in unit coordinates of the whole normalized page (GEO-G4b): same x (the
    /// segment spans the page width), y rescaled from the segment to the page. Null when the box is missing or not a valid box.
    /// </summary>
    public static AiBoundingBox? ToPage(AiBoundingBox? box, ReceiptSegmentGeometry normalized)
    {
        if (box is null || normalized.PageHeight <= 0 || box.X < 0 || box.Y < 0 || box.Width <= 0 || box.Height <= 0 ||
            box.X + box.Width > 1 || box.Y + box.Height > 1) return null;
        decimal pageHeight = normalized.PageHeight;
        var top = (normalized.Top + box.Y * normalized.Height) / pageHeight;
        var bottom = (normalized.Top + (box.Y + box.Height) * normalized.Height) / pageHeight;
        var y0 = Math.Round(top, Decimals, MidpointRounding.ToEven);
        var y1 = Math.Min(1m, Math.Round(bottom, Decimals, MidpointRounding.ToEven));
        return y1 > y0 ? new AiBoundingBox(box.X, y0, box.Width, y1 - y0) : null;
    }

    /// <summary>
    /// Every box of a segment read on the normalized page, mapped to the derivative band (see <see cref="ToBand"/>); evidence
    /// and fragments also keep the exact box as read, on the whole normalized page, with the geometry version (GEO-G4b), but
    /// only when the mapped box survives (G4c, review L7: never a normalized box without its original one). A box that was read
    /// but cannot be mapped (degenerate, or on the padding outside the photographed frame) keeps the segment warning
    /// <c>InvalidBoundingBox</c>, exactly as an invalid box on a page read as stored.
    /// </summary>
    public static AiReceiptExtraction ToBand(AiReceiptExtraction value, ReceiptSegmentGeometry normalized, int normalizedWidth,
        ReceiptSegmentGeometry band, int derivativeWidth, Homography toDerivative, string geometryVersion)
    {
        var lost = false;
        AiBoundingBox? Box(AiBoundingBox? box) => ToBand(box, normalized, normalizedWidth, band, derivativeWidth, toDerivative);
        (AiBoundingBox? Bbox, AiBoundingBox? Exact, string? Version) Mapped(AiBoundingBox? box)
        {
            var mapped = Box(box);
            if (box is not null && mapped is null) lost = true;
            var exact = mapped is null ? null : ToPage(box, normalized);
            return (mapped, exact, exact is null ? null : geometryVersion);
        }
        IReadOnlyList<AiEvidence> Evidence(IReadOnlyList<AiEvidence> items) => items.Select(item =>
        {
            var (bbox, exact, version) = Mapped(item.Bbox);
            return item with { Bbox = bbox, NormalizedBbox = exact, GeometryVersion = version };
        }).ToArray();
        var mappedValue = value with
        {
            Merchant = value.Merchant with { Evidence = Evidence(value.Merchant.Evidence) },
            Document = value.Document with { Evidence = Evidence(value.Document.Evidence) },
            Fragments = value.Fragments.Select(fragment =>
            {
                var (bbox, exact, version) = Mapped(fragment.Bbox);
                return fragment with { Bbox = bbox, RawBbox = Box(fragment.RawBbox), NormalizedBbox = exact, GeometryVersion = version };
            }).ToArray(),
            Lines = value.Lines.Select(line => line with { Evidence = Evidence(line.Evidence) }).ToArray(),
            Adjustments = value.Adjustments.Select(adjustment => adjustment with { Evidence = Evidence(adjustment.Evidence) }).ToArray(),
            Payments = value.Payments.Select(payment => payment with { Evidence = Evidence(payment.Evidence) }).ToArray()
        };
        return lost && !mappedValue.Warnings.Contains(InvalidBoundingBox)
            ? mappedValue with { Warnings = [.. mappedValue.Warnings, InvalidBoundingBox] }
            : mappedValue;
    }

    /// <summary>The segment warning of a box that cannot be placed on the stored page (same code as ReceiptExtractionMapper).</summary>
    internal const string InvalidBoundingBox = "InvalidBoundingBox";

    private static readonly decimal Scale = (decimal)Math.Pow(10, Decimals);

    private static decimal Floor(double value) => Math.Max(0m, (decimal)Math.Floor(value * (double)Scale) / Scale);

    private static decimal Ceiling(double value) => (decimal)Math.Ceiling(value * (double)Scale) / Scale;
}

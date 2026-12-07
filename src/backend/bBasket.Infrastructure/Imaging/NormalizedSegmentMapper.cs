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

    /// <summary>Every box of a segment read on the normalized page, mapped to the derivative band (see <see cref="ToBand"/>).</summary>
    public static AiReceiptExtraction ToBand(AiReceiptExtraction value, ReceiptSegmentGeometry normalized, int normalizedWidth,
        ReceiptSegmentGeometry band, int derivativeWidth, Homography toDerivative)
    {
        AiBoundingBox? Box(AiBoundingBox? box) => ToBand(box, normalized, normalizedWidth, band, derivativeWidth, toDerivative);
        IReadOnlyList<AiEvidence> Evidence(IReadOnlyList<AiEvidence> items) => items.Select(item => item with { Bbox = Box(item.Bbox) }).ToArray();
        return value with
        {
            Merchant = value.Merchant with { Evidence = Evidence(value.Merchant.Evidence) },
            Document = value.Document with { Evidence = Evidence(value.Document.Evidence) },
            Fragments = value.Fragments.Select(fragment => fragment with { Bbox = Box(fragment.Bbox), RawBbox = Box(fragment.RawBbox) })
                .ToArray(),
            Lines = value.Lines.Select(line => line with { Evidence = Evidence(line.Evidence) }).ToArray(),
            Adjustments = value.Adjustments.Select(adjustment => adjustment with { Evidence = Evidence(adjustment.Evidence) }).ToArray(),
            Payments = value.Payments.Select(payment => payment with { Evidence = Evidence(payment.Evidence) }).ToArray()
        };
    }

    private static readonly decimal Scale = (decimal)Math.Pow(10, Decimals);

    private static decimal Floor(double value) => Math.Max(0m, (decimal)Math.Floor(value * (double)Scale) / Scale);

    private static decimal Ceiling(double value) => (decimal)Math.Ceiling(value * (double)Scale) / Scale;
}

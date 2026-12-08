using SkiaSharp;

namespace bBasket.Infrastructure.Imaging;

/// <summary>
/// G5: the physical printed rows of a normalized page (contract-A detector, <see cref="ReceiptRowDetector"/>), stored with the
/// page geometry. Every coordinate is a fraction of the normalized image (x of its width, y of its height), so the rows stay
/// valid for any display size; a row is the band [Top, Bottom] measured at its horizontal centre ((Left + Right) / 2), tilted
/// by AngleDegrees (positive = going down to the right): its quad is (Left, Top − d), (Right, Top + d), (Right, Bottom + d),
/// (Left, Bottom − d) with d = tan(angle) · (Right − Left) / 2 in pixels. Confidence 0 = the strip of the row was beyond the
/// detector's angle range (curled paper). Rows are evidence of the print layout only: nothing reads them to change amounts.
/// </summary>
public sealed record NormalizedPageRows(string Version, int Width, int Height, double Pitch, double AngleDegrees,
    IReadOnlyList<NormalizedPageRow> Rows, IReadOnlyList<NormalizedRowGap> Gaps)
{
    private const int Decimals = 6;

    /// <summary>Rows of the stored normalized derivative (decoded by SkiaSharp, the image the transcriber and the UI see).</summary>
    public static NormalizedPageRows? Detect(byte[] normalizedJpeg)
    {
        using var data = SKData.CreateCopy(normalizedJpeg);
        using var bitmap = SKBitmap.Decode(data);
        return bitmap is null ? null : From(ReceiptRowDetector.Detect(GrayImage.FromBitmap(bitmap)), bitmap.Width, bitmap.Height);
    }

    /// <summary>A pixel row model of a <paramref name="width"/>×<paramref name="height"/> image in unit coordinates.</summary>
    public static NormalizedPageRows From(PrintedRowModel model, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        double X(double value) => Math.Round(Math.Clamp(value / width, 0, 1), Decimals);
        double Y(double value) => Math.Round(Math.Clamp(value / height, 0, 1), Decimals);
        return new NormalizedPageRows(model.Version, width, height, Y(model.Pitch), Math.Round(model.AngleDegrees, 3),
            model.Rows.Select(row => new NormalizedPageRow(row.Index, Y(row.Top), Y(row.Bottom), X(row.Left), X(row.Right),
                Math.Round(row.AngleDegrees, 3), Math.Round(row.Confidence, 4), row.AmountColumnInk)).ToArray(),
            model.Gaps.Select(gap => new NormalizedRowGap(Y(gap.Top), Y(gap.Bottom), gap.AboveRow)).ToArray());
    }
}

/// <summary>One printed row of <see cref="NormalizedPageRows"/> (unit coordinates of the normalized image).</summary>
public sealed record NormalizedPageRow(int Index, double Top, double Bottom, double Left, double Right, double AngleDegrees,
    double Confidence, bool AmountColumnInk);

/// <summary>Whitespace between two rows of <see cref="NormalizedPageRows"/>; AboveRow is the index of the row above.</summary>
public sealed record NormalizedRowGap(double Top, double Bottom, int AboveRow);

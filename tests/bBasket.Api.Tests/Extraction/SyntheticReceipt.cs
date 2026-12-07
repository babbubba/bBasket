using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Imaging;
using SkiaSharp;

namespace bBasket.Api.Tests.Extraction;

/// <summary>
/// Synthetic printed receipts for the row detector and the box refiner (GEO G1/G2): text-like strokes on white paper, rendered
/// with SkiaSharp. No photo and no real receipt text is involved. A row has a description from <see cref="SyntheticRow.Start"/>
/// to <see cref="SyntheticRow.End"/> and, when <see cref="SyntheticRow.Amount"/>, a price in the amount column (x 600..680 of
/// the default 800 px page, i.e. inside the right fifth of the 100..700 region the layouts use; it ends at
/// <see cref="SyntheticRow.AmountEnd"/>). <see cref="SyntheticRow.Digits"/> draws the description as digit-like glyphs: a bar at
/// the top and at the bottom joined by a one-pixel stem, so the row is thin in its middle.
/// </summary>
internal sealed record SyntheticRow(double Center, int Height = 14, int Start = 120, int End = 460, bool Amount = true, int AmountEnd = 680,
    bool Digits = false);

internal static class SyntheticReceipt
{
    public const int Width = 800;
    public const int RegionLeft = 100;
    public const int RegionRight = 700;

    /// <summary>Rows at a uniform pitch from <paramref name="firstCenter"/>.</summary>
    public static List<SyntheticRow> Uniform(int count, double firstCenter = 200, double pitch = 24)
        => Enumerable.Range(0, count).Select(index => new SyntheticRow(firstCenter + index * pitch, End: 460 - index % 3 * 40)).ToList();

    /// <summary>
    /// The page as JPEG (quality 90, as the tiles are encoded), rotated by <paramref name="angle"/> degrees around its centre
    /// (positive = rows go down to the right). <paramref name="blocks"/> are dense square blocks (QR-like) drawn as they are.
    /// </summary>
    public static byte[] Render(IEnumerable<SyntheticRow> rows, int height = 900, double angle = 0, IEnumerable<SKRect>? blocks = null,
        int width = Width)
    {
        using var bitmap = Bitmap(rows, height, angle, blocks, width);
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    public static GrayImage Gray(IEnumerable<SyntheticRow> rows, int height = 900, double angle = 0, IEnumerable<SKRect>? blocks = null)
    {
        using var data = SKData.CreateCopy(Render(rows, height, angle, blocks));
        using var bitmap = SKBitmap.Decode(data);
        return GrayImage.FromBitmap(bitmap);
    }

    public static SKBitmap Bitmap(IEnumerable<SyntheticRow> rows, int height = 900, double angle = 0, IEnumerable<SKRect>? blocks = null,
        int width = Width)
    {
        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var ink = new SKPaint { Color = new SKColor(30, 30, 30), IsAntialias = true };
        canvas.Save();
        canvas.RotateDegrees((float)angle, width / 2f, height / 2f);
        foreach (var row in rows)
        {
            var top = (float)(row.Center - row.Height / 2.0);
            var index = 0;
            // Glyph-like strokes: 3 px wide, every 7 px, uneven height, a word gap every sixth stroke.
            for (var x = row.Start; x + 3 <= row.End; x += 7, index++)
            {
                if (index % 6 == 5) { x += 6; continue; }
                if (row.Digits)
                {
                    canvas.DrawRect(x, top, 5, 3, ink);
                    canvas.DrawRect(x, top + row.Height - 3, 5, 3, ink);
                    canvas.DrawRect(x + 2, top, 1, row.Height, ink);
                    continue;
                }
                var shortening = index % 4 == 1 ? 3 : index % 4 == 3 ? 1 : 0;
                canvas.DrawRect(x, top + shortening, 3, row.Height - shortening, ink);
            }
            if (!row.Amount) continue;
            for (var x = 600; x + 3 <= row.AmountEnd; x += 8) canvas.DrawRect(x, top, 3, row.Height, ink);
        }
        canvas.Restore();
        foreach (var block in blocks ?? [])
        {
            // A QR-like block: dense modules of 6 px.
            for (var y = block.Top; y < block.Bottom; y += 6)
                for (var x = block.Left; x < block.Right; x += 6)
                    if (((int)((x - block.Left) / 6) * 7 + (int)((y - block.Top) / 6) * 3) % 5 < 3) canvas.DrawRect(x, y, 6, 6, ink);
        }
        return bitmap;
    }

    /// <summary>Where a row centre (at the middle of its ink) lands after the page rotation.</summary>
    public static double RotatedCenter(SyntheticRow row, int height = 900, double angle = 0)
    {
        var middle = (row.Start + (row.Amount ? row.AmountEnd : row.End)) / 2.0;
        var (cx, cy) = (Width / 2.0, height / 2.0);
        var radians = angle * Math.PI / 180;
        return cy + (middle - cx) * Math.Sin(radians) + (row.Center - cy) * Math.Cos(radians);
    }

    /// <summary>
    /// The transcriber's even split of a region: <paramref name="texts"/> as Estimated table rows sharing the region
    /// [top, bottom) between x <see cref="RegionLeft"/> and <see cref="RegionRight"/>.
    /// </summary>
    public static AiLayoutLine[] Split(double top, double bottom, IReadOnlyList<string> texts, int height = 900)
    {
        var share = (bottom - top) / texts.Count;
        return texts.Select((text, index) => new AiLayoutLine(text,
            new AiBoundingBox(Round((double)RegionLeft / Width), Round((top + share * index) / height), Round((double)(RegionRight - RegionLeft) / Width),
                Round(share / height)), AiBoxQuality.Estimated, AiLayoutRole.TableRow)).ToArray();

        static decimal Round(double value) => Math.Round((decimal)value, 6);
    }

    /// <summary>Article texts with an amount: «ARTICOLO n 1,n0».</summary>
    public static string[] Articles(int count, int from = 0)
        => Enumerable.Range(from, count).Select(index => $"ARTICOLO {index} 1,{index % 10}0").ToArray();

    /// <summary>Centre (pixels) of a box normalized to a page of the given height.</summary>
    public static double CenterOf(AiBoundingBox box, int height = 900) => (double)(box.Y + box.Height / 2) * height;

    public static (double Top, double Bottom) VerticalOf(AiBoundingBox box, int height = 900)
        => ((double)box.Y * height, (double)(box.Y + box.Height) * height);
}

using bBasket.Infrastructure.Ai;
using SkiaSharp;

namespace bBasket.Api.Tests.Extraction.Integrity;

/// <summary>
/// One printed row of a synthetic page for the box refiner (GEO G1/G2 review helper, promoted from the 2026-12-08 probes): a
/// description from <see cref="Start"/> to <see cref="End"/> and, when <see cref="Amount"/>, a price in the amount column (x 600..680
/// of the 800 px page, inside the right fifth of the 100..700 region the layouts use). No photo and no real receipt text.
/// </summary>
internal sealed record IntegrityRow(double Center, int Height = 14, int Start = 120, int End = 460, bool Amount = true, int AmountEnd = 680);

/// <summary>Deterministic synthetic pages (text-like strokes rendered with SkiaSharp, JPEG quality 90 as the tiles are encoded).</summary>
internal static class IntegrityPage
{
    public const int Width = 800;
    public const int RegionLeft = 100;
    public const int RegionRight = 700;
    public const double Pitch = 24;

    /// <summary>Rows at a uniform pitch from <paramref name="firstCenter"/>.</summary>
    public static List<IntegrityRow> Uniform(int count, double firstCenter = 200, double pitch = Pitch)
        => Enumerable.Range(0, count).Select(index => new IntegrityRow(firstCenter + index * pitch, End: 460 - index % 3 * 40)).ToList();

    /// <summary>The page as JPEG, rotated by <paramref name="angle"/> degrees around its centre (positive = rows go down to the right).</summary>
    public static byte[] Render(IEnumerable<IntegrityRow> rows, int height = 900, double angle = 0)
    {
        using var bitmap = new SKBitmap(Width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            using var ink = new SKPaint { Color = new SKColor(30, 30, 30), IsAntialias = true };
            canvas.Save();
            canvas.RotateDegrees((float)angle, Width / 2f, height / 2f);
            foreach (var row in rows)
            {
                var top = (float)(row.Center - row.Height / 2.0);
                var index = 0;
                // Glyph-like strokes: 3 px wide, every 7 px, uneven height, a word gap every sixth stroke.
                for (var x = row.Start; x + 3 <= row.End; x += 7, index++)
                {
                    if (index % 6 == 5) { x += 6; continue; }
                    var shortening = index % 4 == 1 ? 3 : index % 4 == 3 ? 1 : 0;
                    canvas.DrawRect(x, top + shortening, 3, row.Height - shortening, ink);
                }
                if (!row.Amount) continue;
                for (var x = 600; x + 3 <= row.AmountEnd; x += 8) canvas.DrawRect(x, top, 3, row.Height, ink);
            }
            canvas.Restore();
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    /// <summary>The transcriber's even split of a region: <paramref name="texts"/> as Estimated table rows sharing [top, bottom).</summary>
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

    /// <summary>Separate price cells exactly around the amount ink of the given printed rows (Detected boxes).</summary>
    public static AiLayoutLine[] PriceCells(IReadOnlyList<IntegrityRow> rows, IEnumerable<int> priced)
        => priced.Select(index => new AiLayoutLine($"1,{index}0",
            new AiBoundingBox(0.74m, (decimal)((rows[index].Center - 8) / 900), 0.11m, 16m / 900))).ToArray();

    public static (double Top, double Bottom) VerticalOf(AiBoundingBox box, int height = 900)
        => ((double)box.Y * height, (double)(box.Y + box.Height) * height);
}

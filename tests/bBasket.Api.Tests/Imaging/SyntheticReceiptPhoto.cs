using bBasket.Infrastructure.Imaging;
using SkiaSharp;

namespace bBasket.Api.Tests.Imaging;

/// <summary>
/// Programmatic receipt photos (no real image, no font): a paper sheet with rows of glyph-sized ink blocks, projected with a
/// known homography onto a background. The ground truth (paper outline, row lines) is known exactly in image pixels.
/// </summary>
internal sealed class SyntheticReceiptPhoto : IDisposable
{
    public const int PaperWidth = 500, PaperHeight = 2400;
    public static readonly SKColor Wood = new(142, 96, 58);

    private readonly (int Width, int Height) paperSize;

    private SyntheticReceiptPhoto(SKBitmap bitmap, Homography paperToImage, IReadOnlyList<(double Y, double X0, double X1)> rows,
        (int Width, int Height) paper)
        => (Bitmap, PaperToImage, Rows, paperSize) = (bitmap, paperToImage, rows, paper);

    public SKBitmap Bitmap { get; }
    /// <summary>Paper pixels → image pixels.</summary>
    public Homography PaperToImage { get; }
    /// <summary>Printed rows in paper pixels: centre line y and horizontal extent.</summary>
    public IReadOnlyList<(double Y, double X0, double X1)> Rows { get; }

    /// <param name="corners">Image positions of the paper's TL, TR, BR, BL corners (may lie outside the frame).</param>
    public static SyntheticReceiptPhoto Render(int width, int height, (double X, double Y)[] corners, SKColor background,
        bool texture = true, int seed = 7, int paperWidth = PaperWidth, int paperHeight = PaperHeight)
    {
        var random = new Random(seed);
        using var paper = new SKBitmap(paperWidth, paperHeight);
        var rows = new List<(double Y, double X0, double X1)>();
        using (var canvas = new SKCanvas(paper))
        using (var ink = new SKPaint { Color = new SKColor(28, 28, 32), IsAntialias = false })
        {
            canvas.Clear(new SKColor(246, 244, 238));
            const int pitch = 30, glyphHeight = 14, glyphWidth = 9;
            for (var top = 40; top + glyphHeight < paperHeight - 40; top += pitch)
            {
                var x = 24 + random.Next(0, 3) * glyphWidth;
                var end = (int)(paperWidth * (0.55 + 0.4 * random.NextDouble()));
                var x0 = x;
                while (x < end - 40)
                {
                    var letters = random.Next(2, 9);
                    for (var letter = 0; letter < letters && x < end; letter++, x += glyphWidth + 3)
                    {
                        var h = glyphHeight - random.Next(0, 4);
                        canvas.DrawRect(x, top + (glyphHeight - h), glyphWidth - random.Next(0, 3), h, ink);
                    }
                    x += 12;
                }
                // Right-aligned amount column.
                var amount = paperWidth - 30 - 5 * (glyphWidth + 3);
                for (var letter = 0; letter < 4; letter++)
                    canvas.DrawRect(amount + letter * (glyphWidth + 3), top, glyphWidth - 1, glyphHeight, ink);
                rows.Add((top + glyphHeight / 2.0, x0, amount + 4 * (glyphWidth + 3)));
            }
        }

        var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(background);
            if (texture)
            {
                using var grain = new SKPaint { IsAntialias = true, StrokeWidth = 2 };
                for (var line = 0; line < 400; line++)
                {
                    var shade = random.Next(-18, 18);
                    grain.Color = new SKColor((byte)Math.Clamp(background.Red + shade, 0, 255),
                        (byte)Math.Clamp(background.Green + shade, 0, 255), (byte)Math.Clamp(background.Blue + shade, 0, 255));
                    var y = random.Next(0, height);
                    canvas.DrawLine(0, y, width, y + random.Next(-30, 30), grain);
                }
            }
            var paperToImage = Homography.FromQuad([(0, 0), (paperWidth, 0), (paperWidth, paperHeight), (0, paperHeight)], corners);
            var m = paperToImage.ToArray();
            var matrix = new SKMatrix((float)m[0], (float)m[1], (float)m[2], (float)m[3], (float)m[4], (float)m[5], (float)m[6],
                (float)m[7], (float)m[8]);
            canvas.SetMatrix(in matrix);
            using var image = SKImage.FromBitmap(paper);
            canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            canvas.Flush();
            return new SyntheticReceiptPhoto(bitmap, paperToImage, rows, (paperWidth, paperHeight));
        }
    }

    /// <summary>Every <paramref name="step"/>-th frame pixel that lies on the paper (inside the projected sheet).</summary>
    public IEnumerable<(double X, double Y)> PaperPointsInFrame(int step = 4)
    {
        var imageToPaper = PaperToImage.Inverse();
        for (var y = 0.5; y < Bitmap.Height; y += step)
        for (var x = 0.5; x < Bitmap.Width; x += step)
        {
            var (px, py) = imageToPaper.Map(x, y);
            if (px >= 0 && py >= 0 && px <= paperSize.Width && py <= paperSize.Height) yield return (x, y);
        }
    }

    public void Dispose() => Bitmap.Dispose();
}

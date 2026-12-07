using bBasket.Infrastructure.Imaging;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace bBasket.Api.Tests.Imaging;

/// <summary>
/// G4c (review L1, L4): the page rotation the analyzer accepts is capped, and crafted inputs end in a recorded outcome
/// (Skipped/Rejected with a reason), never in an exception. Shares the serial collection of the analyzer tests.
/// </summary>
[Collection(nameof(ImagingPerformance))]
public sealed class ReceiptGeometryRobustnessTests(ITestOutputHelper output)
{
    private static readonly OpenCvReceiptGeometryAnalyzer Analyzer = new(new ReceiptNormalizationOptions());

    /// <summary>A 360×1800 receipt rotated by <paramref name="degrees"/> about the centre of a 1080×1920 photo, fully in frame.</summary>
    private static SyntheticReceiptPhoto Rotated(double degrees)
    {
        var radians = degrees * Math.PI / 180;
        (double X, double Y) Corner(double x, double y) =>
            (540 + x * Math.Cos(radians) - y * Math.Sin(radians), 960 + x * Math.Sin(radians) + y * Math.Cos(radians));
        return SyntheticReceiptPhoto.Render(1080, 1920, [Corner(-180, -900), Corner(180, -900), Corner(180, 900), Corner(-180, 900)],
            SyntheticReceiptPhoto.Wood, seed: 5);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(-25)]
    public void Rotation_beyond_the_cap_is_skipped_with_the_edge_angle_reason(double degrees)
    {
        using var scene = Rotated(degrees);
        using var analysis = Analyzer.Analyze(scene.Bitmap);
        Assert.Equal((PageGeometryStatus.Skipped, PageGeometryReasons.EdgeAngle), (analysis.Geometry.Status, analysis.Geometry.Reason));
        Assert.Null(analysis.Normalized);
        Assert.True(Math.Abs(analysis.Geometry.Metrics.LeftEdgeAngle!.Value) > OpenCvReceiptGeometryAnalyzer.MaxEdgeAngle);
    }

    [Fact]
    public void Rotation_within_the_cap_is_still_normalized()
    {
        using var scene = Rotated(8);
        using var analysis = Analyzer.Analyze(scene.Bitmap);
        Assert.Equal(PageGeometryStatus.Applied, analysis.Geometry.Status);
    }

    [Fact]
    public void Thinning_never_empties_a_strip_and_an_empty_projection_scores_nothing()
    {
        // All ink in odd columns, stride 2: thinning by column would keep nothing; it falls back to every other point.
        var xs = Enumerable.Range(0, 40_000).Select(i => (float)(2 * (i % 300) + 1)).ToList();
        var ys = Enumerable.Range(0, 40_000).Select(i => (float)(i / 300)).ToList();
        OpenCvReceiptGeometryAnalyzer.Run.Thin(xs, ys);
        Assert.InRange(xs.Count, 60, 20_000);
        Assert.Equal(xs.Count, ys.Count);
        Assert.Equal(0, OpenCvReceiptGeometryAnalyzer.Run.Score([], [], 10, 10, 0));
        Assert.Equal(0, OpenCvReceiptGeometryAnalyzer.Run.Score([1f], [1f], double.NaN, 10, 0));
        Assert.Equal(0, OpenCvReceiptGeometryAnalyzer.Run.Score([1f, 2f], [1f], 10, 10, 0));
    }

    /// <summary>
    /// Deterministic crafted pages (noise, stripes, checkerboards, gradients, blobs, extreme aspect ratios, sizes 64–2449 px):
    /// every one ends in an outcome, Applied ones with finite matrices.
    /// </summary>
    [Fact]
    public void Crafted_pages_always_end_in_a_recorded_outcome()
    {
        var outcomes = new Dictionary<string, int>(StringComparer.Ordinal);
        var random = new Random(20261207);
        int[] sides = [64, 65, 97, 200, 513, 1080, 1920, 2449];
        var cases = 0;
        foreach (var width in sides)
        foreach (var height in sides)
        {
            if ((long)width * height > 6_000_000) continue;
            foreach (var pattern in Enumerable.Range(0, 3))
            {
                using var bitmap = Crafted(width, height, (pattern + width + height) % 7, random);
                var geometry = Analyze(bitmap);
                cases++;
                Assert.NotNull(geometry.Reason ?? (geometry.Status == PageGeometryStatus.Applied ? "applied" : null));
                if (geometry.Status == PageGeometryStatus.Applied)
                    Assert.All(geometry.ToNormalized!.Concat(geometry.ToDerivative!), value => Assert.True(double.IsFinite(value)));
                var key = $"{geometry.Status}:{geometry.Reason}";
                outcomes[key] = outcomes.GetValueOrDefault(key) + 1;
            }
        }
        output.WriteLine($"{cases} crafted pages: " + string.Join(", ", outcomes.OrderBy(item => item.Key).Select(item => $"{item.Key} {item.Value}")));
    }

    /// <summary>
    /// Random synthetic receipts (seeded): random quads with rotation up to ±40°, perspective, partial framing and sizes from 64 to
    /// 2400 px. Every analysis ends in an outcome; Applied ones respect the rotation cap and have finite matrices.
    /// </summary>
    [Fact]
    public void Random_receipt_quads_always_end_in_a_recorded_outcome()
    {
        var outcomes = new Dictionary<string, int>(StringComparer.Ordinal);
        var random = new Random(608);
        for (var index = 0; index < 48; index++)
        {
            var width = random.Next(64, 1300);
            var height = random.Next(64, 2401);
            var angle = (random.NextDouble() * 2 - 1) * 40 * Math.PI / 180;
            var (cx, cy) = (width * (0.3 + 0.4 * random.NextDouble()), height * (0.3 + 0.4 * random.NextDouble()));
            var (half, tall) = (width * (0.1 + 0.3 * random.NextDouble()), height * (0.3 + 0.5 * random.NextDouble()));
            var skew = (random.NextDouble() * 2 - 1) * 0.3;
            (double X, double Y) Corner(double x, double y)
            {
                var scale = 1 + skew * y / tall;
                return (cx + x * scale * Math.Cos(angle) - y * Math.Sin(angle), cy + x * scale * Math.Sin(angle) + y * Math.Cos(angle));
            }
            using var scene = SyntheticReceiptPhoto.Render(width, height,
                [Corner(-half, -tall), Corner(half, -tall), Corner(half, tall), Corner(-half, tall)], SyntheticReceiptPhoto.Wood,
                texture: index % 2 == 0, seed: index);
            var geometry = Analyze(scene.Bitmap);
            if (geometry.Status == PageGeometryStatus.Applied)
            {
                Assert.All(geometry.ToNormalized!.Concat(geometry.ToDerivative!), value => Assert.True(double.IsFinite(value)));
                Assert.True(Math.Abs(geometry.Metrics.LeftEdgeAngle!.Value) <= OpenCvReceiptGeometryAnalyzer.MaxEdgeAngle);
                Assert.True(Math.Abs(geometry.Metrics.RightEdgeAngle!.Value) <= OpenCvReceiptGeometryAnalyzer.MaxEdgeAngle);
            }
            else Assert.False(string.IsNullOrEmpty(geometry.Reason));
            var key = $"{geometry.Status}:{geometry.Reason}";
            outcomes[key] = outcomes.GetValueOrDefault(key) + 1;
        }
        output.WriteLine("48 random quads: " + string.Join(", ", outcomes.OrderBy(item => item.Key).Select(item => $"{item.Key} {item.Value}")));
    }

    private static PageGeometry Analyze(SKBitmap bitmap)
    {
        using var analysis = Analyzer.Analyze(bitmap);
        return analysis.Geometry;
    }

    private static SKBitmap Crafted(int width, int height, int pattern, Random random)
    {
        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { IsAntialias = false };
        canvas.Clear(pattern % 2 == 0 ? SKColors.White : new SKColor(120, 80, 50));
        switch (pattern)
        {
            case 0: // salt and pepper noise
                for (var i = 0; i < width * height / 8; i++)
                    bitmap.SetPixel(random.Next(width), random.Next(height), random.Next(2) == 0 ? SKColors.Black : SKColors.White);
                break;
            case 1: // vertical stripes in odd columns only
                paint.Color = SKColors.White;
                for (var x = 1; x < width; x += 2) canvas.DrawRect(x, 0, 1, height, paint);
                break;
            case 2: // checkerboard of glyph-sized squares
                paint.Color = SKColors.Black;
                for (var y = 0; y < height; y += 14)
                for (var x = (y / 14) % 2 * 14; x < width; x += 28) canvas.DrawRect(x, y, 14, 14, paint);
                break;
            case 3: // a white slab touching every side but one, with dense rows of ink
                paint.Color = SKColors.White;
                canvas.DrawRect(width * 0.3f, -1, width * 0.7f + 1, height + 2, paint);
                paint.Color = SKColors.Black;
                for (var y = 4; y < height; y += 6) canvas.DrawRect(width * 0.32f, y, width * 0.6f, 3, paint);
                break;
            case 4: // horizontal gradient
                for (var x = 0; x < width; x++)
                {
                    paint.Color = new SKColor((byte)(255 * x / width), (byte)(255 * x / width), (byte)(255 * x / width));
                    canvas.DrawRect(x, 0, 1, height, paint);
                }
                break;
            case 5: // a degenerate sliver of paper: one pixel wide
                paint.Color = SKColors.White;
                canvas.DrawRect(width / 2f, 0, 1, height, paint);
                break;
            default: // random white blobs with ink
                for (var i = 0; i < 12; i++)
                {
                    paint.Color = SKColors.White;
                    var (x, y) = (random.Next(width), random.Next(height));
                    canvas.DrawRect(x, y, random.Next(1, width), random.Next(1, height), paint);
                    paint.Color = SKColors.Black;
                    canvas.DrawRect(x + 3, y + 3, random.Next(1, 30), random.Next(1, 20), paint);
                }
                break;
        }
        return bitmap;
    }
}

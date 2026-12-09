using System.Diagnostics;
using bBasket.Infrastructure.Imaging;
using bBasket.Infrastructure.Storage;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace bBasket.Api.Tests.Imaging;

/// <summary>
/// GEO-UX G4 acceptance on synthetic photos (GEO-UX-PLAN §12, preprocessing): no crop inside the paper, residual row angle
/// ≤1° in the centre, coordinate round trip &lt;0.5 px, fallback with a reason, ≤300 ms per page with fixed threads, native memory
/// released. Ground truth comes from the known projection of the synthetic sheet, never from the analyzer itself. Runs alone,
/// after the parallel test collections: timing and the process working set are only meaningful without concurrent tests.
/// </summary>
[Collection(nameof(ImagingPerformance))]
public sealed class ReceiptGeometryAnalyzerTests(ITestOutputHelper output)
{
    private static readonly OpenCvReceiptGeometryAnalyzer Analyzer = new(new ReceiptNormalizationOptions());

    /// <summary>Tilted, foreshortened long receipt on wood, leaving the frame at the top and the bottom.</summary>
    internal static SyntheticReceiptPhoto TiltedLongReceipt(int seed = 7) => SyntheticReceiptPhoto.Render(1080, 1920,
        [(260, -40), (760, -10), (730, 1960), (300, 1940)], SyntheticReceiptPhoto.Wood, seed: seed);

    [Fact]
    public void Tilted_foreshortened_receipt_is_normalized_without_cropping_the_paper()
    {
        using var scene = TiltedLongReceipt();
        using var analysis = Analyzer.Analyze(scene.Bitmap);
        var geometry = analysis.Geometry;
        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(geometry));
        Assert.Equal(PageGeometryStatus.Applied, geometry.Status);
        Assert.Null(geometry.Reason);
        Assert.Equal(PageGeometry.CurrentVersion, geometry.Version);
        Assert.True(geometry.Metrics.TouchesTop && geometry.Metrics.TouchesBottom);
        Assert.Null(geometry.RowDetectorVersion);
        var normalized = Assert.IsType<SKBitmap>(analysis.Normalized);
        Assert.Equal((geometry.NormalizedWidth, geometry.NormalizedHeight), (normalized.Width, normalized.Height));
        var toNormalized = Homography.FromArray(geometry.ToNormalized!);
        var toDerivative = Homography.FromArray(geometry.ToDerivative!);
        int width = normalized.Width, height = normalized.Height;

        // No crop inside the paper: every paper pixel of the frame lands inside the normalized image, and the side margins are at
        // least ~2% of the paper width (1.5% asserted: the fitted edge is within a pixel of the true one).
        var mapped = scene.PaperPointsInFrame().Select(point => toNormalized.Map(point.X, point.Y)).ToArray();
        Assert.All(mapped, point => Assert.True(point.X >= 0 && point.Y >= -0.5 && point.X <= width && point.Y <= height + 0.5,
            $"Paper point mapped outside the normalized image: {point}"));
        var paperWidth = mapped.Max(point => point.X) - mapped.Min(point => point.X);
        Assert.True(mapped.Min(point => point.X) >= 0.015 * paperWidth, $"left margin {mapped.Min(point => point.X)}");
        Assert.True(width - mapped.Max(point => point.X) >= 0.015 * paperWidth, $"right margin {width - mapped.Max(point => point.X)}");
        // Paper touching the frame top/bottom: no vertical crop at all. The output spans the mapped frame edges, which are slanted
        // after the warp, so only the white wedge between the slanted edge and the image border is left above and below the paper.
        output.WriteLine($"paper y range in normalized: {mapped.Min(point => point.Y):F1} .. {mapped.Max(point => point.Y):F1} of {height}");
        Assert.True(mapped.Min(point => point.Y) <= 0.02 * height && mapped.Max(point => point.Y) >= 0.98 * height);

        // Centre rows (the middle 75% of the frame) are horizontal within 1°, measured on the true printed rows.
        var central = scene.Rows.Select(row => (Left: scene.PaperToImage.Map(row.X0, row.Y), Right: scene.PaperToImage.Map(row.X1, row.Y)))
            .Where(row => row.Left.Y > 0.125 * scene.Bitmap.Height && row.Left.Y < 0.875 * scene.Bitmap.Height).ToArray();
        Assert.NotEmpty(central);
        var worst = central.Max(row =>
        {
            var (lx, ly) = toNormalized.Map(row.Left.X, row.Left.Y);
            var (rx, ry) = toNormalized.Map(row.Right.X, row.Right.Y);
            return Math.Abs(Math.Atan2(ry - ly, rx - lx) * 180 / Math.PI);
        });
        output.WriteLine($"worst central row angle after normalization: {worst:F3}°");
        Assert.True(worst <= 1.0, $"central residual {worst}");

        // Round trip derivative ↔ normalized below half a pixel over the whole frame.
        var roundTrip = Grid(scene.Bitmap.Width, scene.Bitmap.Height).Max(point =>
        {
            var (x, y) = toNormalized.Map(point.X, point.Y);
            var (bx, by) = toDerivative.Map(x, y);
            return Math.Max(Math.Abs(bx - point.X), Math.Abs(by - point.Y));
        });
        Assert.True(roundTrip < 0.5, $"round trip {roundTrip}");
        Assert.True(geometry.Metrics.ScaleMax <= 1.35 && geometry.Metrics.ScaleMin >= 0.7);
        Assert.True(geometry.Metrics.CentreResidual <= 1.0);
        Assert.True(geometry.Metrics.SpreadAfter <= geometry.Metrics.SpreadBefore + 0.2);
        Assert.True((long)width * height <= (long)scene.Bitmap.Width * scene.Bitmap.Height);
    }

    [Fact]
    public void Receipt_inside_the_frame_is_cropped_on_all_sides_outside_the_paper_only()
    {
        using var scene = SyntheticReceiptPhoto.Render(1080, 1920, [(300, 140), (790, 175), (760, 1790), (330, 1770)],
            SyntheticReceiptPhoto.Wood, paperHeight: 1700, seed: 11);
        using var analysis = Analyzer.Analyze(scene.Bitmap);
        var geometry = analysis.Geometry;
        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(geometry));
        Assert.Equal(PageGeometryStatus.Applied, geometry.Status);
        var toNormalized = Homography.FromArray(geometry.ToNormalized!);
        var mapped = scene.PaperPointsInFrame().Select(point => toNormalized.Map(point.X, point.Y)).ToArray();
        var paperWidth = mapped.Max(point => point.X) - mapped.Min(point => point.X);
        var margin = 0.015 * paperWidth;
        Assert.True(mapped.Min(point => point.X) >= margin && mapped.Min(point => point.Y) >= margin);
        Assert.True(geometry.NormalizedWidth - mapped.Max(point => point.X) >= margin);
        Assert.True(geometry.NormalizedHeight - mapped.Max(point => point.Y) >= margin);
        Assert.False(geometry.Metrics.TouchesTop || geometry.Metrics.TouchesBottom);
    }

    [Fact]
    public void Missing_side_edge_falls_back_with_a_reason()
    {
        // The paper leaves the frame on the right: one side edge is not visible, nothing is guessed.
        using var scene = SyntheticReceiptPhoto.Render(1080, 1920, [(620, -40), (1130, -20), (1110, 1960), (640, 1950)],
            SyntheticReceiptPhoto.Wood);
        using var analysis = Analyzer.Analyze(scene.Bitmap);
        AssertFallback(analysis, PageGeometryStatus.Skipped, PageGeometryReasons.EdgeMissing);
        Assert.True(analysis.Geometry.Metrics.TouchesRight);
    }

    [Fact]
    public void Paper_on_a_white_background_falls_back_with_a_reason()
    {
        using var scene = SyntheticReceiptPhoto.Render(1080, 1920, [(260, -40), (760, -10), (730, 1960), (300, 1940)],
            new SKColor(248, 247, 244), texture: false);
        using var analysis = Analyzer.Analyze(scene.Bitmap);
        Assert.NotEqual(PageGeometryStatus.Applied, analysis.Geometry.Status);
        Assert.NotNull(analysis.Geometry.Reason);
        Assert.Null(analysis.Normalized);
        Assert.Null(analysis.Geometry.ToNormalized);
        output.WriteLine($"white background: {analysis.Geometry.Status} {analysis.Geometry.Reason}");
    }

    [Fact]
    public void Receipt_rotated_by_ninety_degrees_is_not_rotated_or_cropped()
    {
        // EXIF orientation is applied by the decoder; a sheet photographed sideways without EXIF stays as it is.
        using var scene = SyntheticReceiptPhoto.Render(1080, 1920, [(980, 300), (980, 800), (80, 820), (80, 290)],
            SyntheticReceiptPhoto.Wood, paperHeight: 1800);
        using var analysis = Analyzer.Analyze(scene.Bitmap);
        Assert.NotEqual(PageGeometryStatus.Applied, analysis.Geometry.Status);
        Assert.NotNull(analysis.Geometry.Reason);
        Assert.Null(analysis.Normalized);
        output.WriteLine($"rotated 90°: {analysis.Geometry.Status} {analysis.Geometry.Reason}");
    }

    [Fact]
    public void Straight_receipt_filling_the_frame_is_left_unchanged()
    {
        using var scene = SyntheticReceiptPhoto.Render(1080, 1920, [(40, -40), (1040, -40), (1040, 1960), (40, 1960)],
            SyntheticReceiptPhoto.Wood, paperWidth: 1000, seed: 3);
        using var analysis = Analyzer.Analyze(scene.Bitmap);
        AssertFallback(analysis, PageGeometryStatus.Skipped, PageGeometryReasons.NotNeeded);
    }

    [Fact]
    public void Tiny_or_oversized_inputs_are_skipped_before_any_native_work()
    {
        using var tiny = new SKBitmap(40, 400);
        AssertFallback(Analyzer.Analyze(tiny), PageGeometryStatus.Skipped, PageGeometryReasons.ImageTooSmall);
        var limited = new OpenCvReceiptGeometryAnalyzer(new ReceiptNormalizationOptions(MaxPixels: 100_000));
        using var large = new SKBitmap(400, 400);
        AssertFallback(limited.Analyze(large), PageGeometryStatus.Skipped, PageGeometryReasons.ImageTooLarge);
    }

    [Fact]
    public void Analysis_is_deterministic_fast_and_releases_native_memory()
    {
        using var scene = TiltedLongReceipt();
        PageGeometry? first = null;
        for (var warmup = 0; warmup < 3; warmup++)
        {
            using var analysis = Analyzer.Analyze(scene.Bitmap);
            first ??= analysis.Geometry;
        }
        var timings = new List<double>();
        for (var run = 0; run < 7; run++)
        {
            var clock = Stopwatch.StartNew();
            using var analysis = Analyzer.Analyze(scene.Bitmap);
            using var encoded = analysis.Normalized!.Encode(SKEncodedImageFormat.Jpeg, ReceiptPageNormalizer.JpegQuality);
            timings.Add(clock.Elapsed.TotalMilliseconds);
            Assert.Equal(first!.ToNormalized, analysis.Geometry.ToNormalized);
            Assert.Equal(first.NormalizedWidth, analysis.Geometry.NormalizedWidth);
        }
        timings.Sort();
        output.WriteLine($"analysis + JPEG encode, 1080x1920, 1 thread: min {timings[0]:F1} ms, median {timings[timings.Count / 2]:F1} ms, " +
            $"max {timings[^1]:F1} ms");
        Assert.True(timings[timings.Count / 2] <= 300, $"median {timings[timings.Count / 2]} ms");

        Settle();
        var before = Environment.WorkingSet;
        for (var run = 0; run < 40; run++)
        {
            using var analysis = Analyzer.Analyze(scene.Bitmap);
        }
        Settle();
        var growth = (Environment.WorkingSet - before) / 1048576.0;
        output.WriteLine($"working set growth over 40 analyses: {growth:F1} MB");
        // One leaked full-resolution BGR matrix per run would be ~6 MB × 40.
        Assert.True(growth < 64, $"working set grew by {growth:F1} MB");
    }

    /// <summary>
    /// Opt-in offline replay on private originals (never committed): set BBASKET_GEOMETRY_SAMPLES to a folder containing
    /// <c>*/original-p0.*</c>. Decoded through the production decoder (EXIF orientation, derivative size).
    /// </summary>
    [Fact]
    public void Private_samples_are_normalized_within_the_acceptance_bounds()
    {
        var folder = Environment.GetEnvironmentVariable("BBASKET_GEOMETRY_SAMPLES");
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
        var files = Directory.EnumerateFiles(folder, "original-p0.*", SearchOption.AllDirectories).Order().ToArray();
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            using var stream = File.OpenRead(file);
            var decoded = ReceiptImageDecoder.Decode(stream, null);
            using var derivative = SKBitmap.Decode(decoded.Bytes);
            ReceiptGeometryAnalysis? analysis = null;
            var timings = new List<double>();
            for (var run = 0; run < 5; run++)
            {
                analysis?.Dispose();
                var clock = Stopwatch.StartNew();
                analysis = Analyzer.Analyze(derivative);
                using var encoded = analysis.Normalized?.Encode(SKEncodedImageFormat.Jpeg, ReceiptPageNormalizer.JpegQuality);
                timings.Add(clock.Elapsed.TotalMilliseconds);
            }
            using (analysis)
            {
                var geometry = analysis!.Geometry;
                var metrics = geometry.Metrics;
                // Only geometry is printed: no pixel, no text, no path.
                output.WriteLine($"sample {Array.IndexOf(files, file)}: {derivative.Width}x{derivative.Height} {geometry.Status} " +
                    $"{geometry.Reason} -> {geometry.NormalizedWidth}x{geometry.NormalizedHeight}; coverage {metrics.PaperCoverage:P1}; " +
                    $"edges {metrics.LeftEdgeAngle:F2}/{metrics.RightEdgeAngle:F2}°; width ratio {metrics.WidthRatio:F3}; before " +
                    $"[{string.Join(" ", metrics.StripAnglesBefore)}] after [{string.Join(" ", metrics.StripAnglesAfter ?? [])}]; " +
                    $"centre {metrics.CentreResidual}; spread {metrics.SpreadBefore} -> {metrics.SpreadAfter}; scale " +
                    $"{metrics.ScaleMin}-{metrics.ScaleMax}; median {timings.Order().ElementAt(2):F1} ms");
                Assert.Equal(PageGeometryStatus.Applied, geometry.Status);
                Assert.True(metrics.CentreResidual <= 1.0);
                Assert.True(timings.Order().ElementAt(2) <= 300);
                // The fitted paper edges (the crop references) stay inside the normalized image with the crop margin.
                Assert.False(metrics.TouchesLeft || metrics.TouchesRight);
            }
        }
    }

    private static void AssertFallback(ReceiptGeometryAnalysis analysis, PageGeometryStatus status, string reason)
    {
        using (analysis)
        {
            Assert.Equal(status, analysis.Geometry.Status);
            Assert.Equal(reason, analysis.Geometry.Reason);
            Assert.Null(analysis.Normalized);
            Assert.Null(analysis.Geometry.ToNormalized);
            Assert.Null(analysis.Geometry.ToDerivative);
            Assert.Null(analysis.Geometry.NormalizedWidth);
        }
    }

    private static IEnumerable<(double X, double Y)> Grid(int width, int height)
    {
        for (var y = 0.0; y <= height; y += height / 16.0)
        for (var x = 0.0; x <= width; x += width / 9.0)
            yield return (x, y);
    }

    private static void Settle()
    {
        for (var i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }
}

/// <summary>Serial collection: its tests run alone, after every parallel collection (timing and memory measurements).</summary>
[CollectionDefinition(nameof(ImagingPerformance), DisableParallelization = true)]
public sealed class ImagingPerformance
{
}

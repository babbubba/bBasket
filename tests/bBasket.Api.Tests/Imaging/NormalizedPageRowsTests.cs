using System.Diagnostics;
using bBasket.Infrastructure.Imaging;
using bBasket.Infrastructure.Storage;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace bBasket.Api.Tests.Imaging;

/// <summary>
/// G5: the contract-A row detector (rows-v1, reused as is) on the normalized page. Ground truth comes from the synthetic sheet's
/// known projection. Shares the serial collection of the analyzer tests (the analyzer is process-wide and timed there).
/// </summary>
[Collection(nameof(ImagingPerformance))]
public sealed class NormalizedPageRowsTests(ITestOutputHelper output)
{
    private static readonly OpenCvReceiptGeometryAnalyzer Analyzer = new(new ReceiptNormalizationOptions());

    [Fact]
    public void Rows_of_the_normalized_page_are_straight_and_match_the_printed_rows()
    {
        using var scene = ReceiptGeometryAnalyzerTests.TiltedLongReceipt();
        using var analysis = Analyzer.Analyze(scene.Bitmap);
        Assert.Equal(PageGeometryStatus.Applied, analysis.Geometry.Status);
        using var encoded = analysis.Normalized!.Encode(SKEncodedImageFormat.Jpeg, ReceiptPageNormalizer.JpegQuality);
        var rows = Assert.IsType<NormalizedPageRows>(NormalizedPageRows.Detect(encoded.ToArray()));
        Assert.Equal(ReceiptRowDetector.Version, rows.Version);
        Assert.Equal((analysis.Geometry.NormalizedWidth, analysis.Geometry.NormalizedHeight), (rows.Width, rows.Height));

        // Truth: printed rows whose whole extent is in the photographed frame, mapped to the normalized image (unit y).
        var toNormalized = Homography.FromArray(analysis.Geometry.ToNormalized!);
        var truth = scene.Rows.Select(row => (Left: scene.PaperToImage.Map(row.X0, row.Y), Right: scene.PaperToImage.Map(row.X1, row.Y)))
            .Where(row => row.Left.Y > 8 && row.Right.Y > 8 && row.Left.Y < scene.Bitmap.Height - 8 && row.Right.Y < scene.Bitmap.Height - 8)
            .Select(row =>
            {
                var (lx, ly) = toNormalized.Map(row.Left.X, row.Left.Y);
                var (rx, ry) = toNormalized.Map(row.Right.X, row.Right.Y);
                return (ly + ry) / 2 / rows.Height;
            }).ToArray();
        output.WriteLine($"rows detected {rows.Rows.Count}, printed in frame {truth.Length}, pitch {rows.Pitch * rows.Height:F1} px");
        Assert.InRange(rows.Rows.Count, truth.Length - 2, truth.Length + 2);
        // Every printed row lies in one detected row band, and the rows are straight after normalization.
        var matched = truth.Count(y => rows.Rows.Any(row => y >= row.Top && y <= row.Bottom));
        Assert.True(matched >= truth.Length - 2, $"{matched}/{truth.Length} printed rows inside a detected row");
        Assert.All(rows.Rows.Where(row => row.Confidence > 0), row => Assert.InRange(row.AngleDegrees, -0.5, 0.5));
        Assert.All(rows.Rows, row =>
        {
            Assert.InRange(row.Top, 0, 1);
            Assert.InRange(row.Bottom, row.Top, 1);
            Assert.InRange(row.Left, 0, row.Right);
            Assert.InRange(row.Right, row.Left, 1);
        });
    }

    [Fact]
    public void Pixel_rows_convert_to_unit_coordinates_of_the_image()
    {
        var model = new PrintedRowModel(ReceiptRowDetector.Version,
            [new PrintedRow(0, 100, 120, 50, 450, 1.25, 0.8, true), new PrintedRow(1, 130, 150, 50, 400, 0, 0, false)],
            [new RowGap(120, 130, 0)], 30, 0.5);
        var rows = NormalizedPageRows.From(model, 500, 1000);
        Assert.Equal(new NormalizedPageRow(0, 0.1, 0.12, 0.1, 0.9, 1.25, 0.8, true), rows.Rows[0]);
        Assert.Equal(new NormalizedPageRow(1, 0.13, 0.15, 0.1, 0.8, 0, 0, false), rows.Rows[1]);
        Assert.Equal(new NormalizedRowGap(0.12, 0.13, 0), Assert.Single(rows.Gaps));
        Assert.Equal((0.03, 0.5, 500, 1000), (rows.Pitch, rows.AngleDegrees, rows.Width, rows.Height));
    }

    [Fact]
    public void A_page_without_print_has_no_rows_but_a_version()
    {
        using var blank = new SKBitmap(300, 600);
        using (var canvas = new SKCanvas(blank)) canvas.Clear(SKColors.White);
        using var encoded = blank.Encode(SKEncodedImageFormat.Jpeg, 90);
        var rows = Assert.IsType<NormalizedPageRows>(NormalizedPageRows.Detect(encoded.ToArray()));
        Assert.Empty(rows.Rows);
        Assert.Equal(ReceiptRowDetector.Version, rows.Version);
        Assert.Null(NormalizedPageRows.Detect([1, 2, 3]));
    }

    /// <summary>
    /// Opt-in offline measurement on private originals (BBASKET_GEOMETRY_SAMPLES, never committed): rows on the derivative vs
    /// on the normalized page (count, angle spread of the confident rows, rows at confidence 0), and how the rows the detector
    /// leaves at confidence 0 on the derivative (curled paper beyond ±3°) read on the normalized page. Numbers only.
    /// </summary>
    [Fact]
    public void Private_samples_rows_on_derivative_and_normalized_page()
    {
        var folder = Environment.GetEnvironmentVariable("BBASKET_GEOMETRY_SAMPLES");
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
        var files = Directory.EnumerateFiles(folder, "original-p0.*", SearchOption.AllDirectories).Order().ToArray();
        foreach (var file in files)
        {
            using var stream = File.OpenRead(file);
            var decoded = ReceiptImageDecoder.Decode(stream, null);
            using var derivative = SKBitmap.Decode(decoded.Bytes);
            var clock = Stopwatch.StartNew();
            var before = ReceiptRowDetector.Detect(GrayImage.FromBitmap(derivative));
            var detectDerivative = clock.ElapsedMilliseconds;
            using var analysis = Analyzer.Analyze(derivative);
            Assert.Equal(PageGeometryStatus.Applied, analysis.Geometry.Status);
            using var encoded = analysis.Normalized!.Encode(SKEncodedImageFormat.Jpeg, ReceiptPageNormalizer.JpegQuality);
            clock.Restart();
            var after = NormalizedPageRows.Detect(encoded.ToArray())!;
            var detectNormalized = clock.ElapsedMilliseconds;

            // The region of the derivative rows at confidence 0, mapped to the normalized page along the paper centre.
            var toNormalized = Homography.FromArray(analysis.Geometry.ToNormalized!);
            var curled = before.Rows.Where(row => row.Confidence == 0).ToArray();
            var region = "none";
            if (curled.Length > 0)
            {
                double top = curled.Min(row => row.Top), bottom = curled.Max(row => row.Bottom);
                var centre = curled.Average(row => (row.Left + row.Right) / 2);
                var y0 = toNormalized.Map(centre, top).Y / after.Height;
                var y1 = toNormalized.Map(centre, bottom).Y / after.Height;
                var inside = after.Rows.Where(row => (row.Top + row.Bottom) / 2 >= y0 && (row.Top + row.Bottom) / 2 <= y1).ToArray();
                region = $"derivative rows at confidence 0: {curled.Length} (y {top:F0}..{bottom:F0} px); same region on the normalized page: " +
                    $"{inside.Length} rows, {inside.Count(row => row.Confidence > 0)} with confidence > 0, " +
                    $"angles {Spread(inside.Where(row => row.Confidence > 0).Select(row => row.AngleDegrees))}";
            }
            output.WriteLine($"sample {Array.IndexOf(files, file)}: derivative rows {before.Rows.Count} (confidence 0: {curled.Length}, " +
                $"angles {Spread(before.Rows.Where(row => row.Confidence > 0).Select(row => row.AngleDegrees))}, {detectDerivative} ms); " +
                $"normalized rows {after.Rows.Count} (confidence 0: {after.Rows.Count(row => row.Confidence == 0)}, " +
                $"angles {Spread(after.Rows.Where(row => row.Confidence > 0).Select(row => row.AngleDegrees))}, {detectNormalized} ms); {region}");
        }
    }

    private static string Spread(IEnumerable<double> angles)
    {
        var values = angles.Order().ToArray();
        return values.Length == 0 ? "-" : $"{values[0]:F2}..{values[^1]:F2}° (p10..p90 {values[values.Length / 10]:F2}..{values[values.Length * 9 / 10]:F2})";
    }
}

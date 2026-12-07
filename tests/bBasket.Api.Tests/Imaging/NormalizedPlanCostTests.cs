using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Imaging;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Storage;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace bBasket.Api.Tests.Imaging;

/// <summary>
/// G4c / M2 (ADR-37): a normalized page is narrower than its derivative (background cropped) but must never need more segments
/// or provider calls: segments and transcription tiles are planned against the current derivative's width, and a page whose
/// normalized plan would still cost more is read on its derivative.
/// </summary>
public sealed class NormalizedPlanCostTests(ITestOutputHelper output)
{
    private static readonly ReceiptExtractionBudget Budget = ReceiptExtractionBudget.Default;

    /// <summary>Shapes of the two private samples (G4 handoff): derivative 1080×1920, normalized 448×1989 (L) and 654×2000 (T).</summary>
    [Theory]
    [InlineData(1080, 1920, 448, 1989)]
    [InlineData(1080, 1920, 654, 2000)]
    [InlineData(1440, 1920, 900, 1900)]
    [InlineData(1000, 2400, 520, 2380)]
    public void Normalized_page_needs_no_more_segments_or_calls_than_its_derivative(int derivedWidth, int derivedHeight,
        int normalizedWidth, int normalizedHeight)
    {
        var page = Page(derivedWidth, derivedHeight, normalizedWidth, normalizedHeight);
        var derivative = new TranscriptionPage(page.Image, page.Image.Data);
        var (normalized, current) = (ReceiptExtractorStage.Cost(page, Budget), ReceiptExtractorStage.Cost(derivative, Budget));
        // Before G4c the normalized page was planned against its own (cropped) width.
        var before = ReceiptExtractionTiles.Plan(new ReceiptImage { PageIndex = 0, Data = page.Source });
        var beforeCalls = before.Sum(segment => Budget.CallsFor(Budget.TilesFor(normalizedWidth, segment.Height)));
        output.WriteLine($"derivative {current}, normalized {normalized}, normalized before G4c ({before.Count}, {beforeCalls})");
        Assert.True(normalized.Segments <= current.Segments, $"segments {normalized.Segments} > {current.Segments}");
        Assert.True(normalized.Calls <= current.Calls, $"calls {normalized.Calls} > {current.Calls}");
        Assert.Same(page, ReceiptExtractorStage.NoCostlier(page, Budget));
    }

    [Fact]
    public void Normalized_page_that_would_cost_more_is_read_on_its_derivative()
    {
        // The perspective stretches the far end past the segment limit (2 × 1080): two segments instead of one.
        var page = Page(1080, 1920, 500, 2300);
        Assert.True(ReceiptExtractorStage.Cost(page, Budget).Segments > ReceiptExtractorStage.Cost(new TranscriptionPage(page.Image,
            page.Image.Data), Budget).Segments);
        var chosen = ReceiptExtractorStage.NoCostlier(page, Budget);
        Assert.False(chosen.Normalized);
        Assert.Equal(page.Image.Data, chosen.Source);
        // A page that is not normalized is returned as is.
        Assert.Same(chosen, ReceiptExtractorStage.NoCostlier(chosen, Budget));
    }

    [Fact]
    public async Task Tiles_of_a_normalized_segment_are_planned_against_the_derivative_width()
    {
        var segment = new AiImage(Jpeg(448, 1989), "image/jpeg");
        var options = new ReceiptTranscriptionOptions();
        async Task<List<(int Width, int Height)>> Reads(ReceiptTranscriptionOptions planned)
        {
            var reads = new List<(int Width, int Height)>();
            var result = await ReceiptTranscription.ReadAsync(segment, planned, (image, _) =>
            {
                using (var tile = SKBitmap.Decode(image.Bytes.ToArray())) reads.Add((tile.Width, tile.Height));
                return Task.FromResult(AiResult<AiReceiptLayout>.Success(new AiReceiptLayout([], false)));
            }, default);
            Assert.NotNull(result.Value);
            return reads;
        }
        // Against the derivative width (1080): two tiles, as the derivative segment would need and the budget reserves.
        var widened = HarnessReceiptExtractor.TranscriptionFor(options, segment, 1080);
        var planned = await Reads(widened);
        Assert.Equal(Budget.TilesFor(1080, 1989), planned.Count);
        Assert.Equal(2, planned.Count);
        Assert.All(planned, tile => Assert.Equal(448, tile.Width));
        // Against its own width: four tiles. No planning width, or one not wider than the image, leaves the options unchanged.
        Assert.Equal(4, (await Reads(options)).Count);
        Assert.Same(options, HarnessReceiptExtractor.TranscriptionFor(options, segment, null));
        Assert.Same(options, HarnessReceiptExtractor.TranscriptionFor(options, segment, 448));
        Assert.Same(options, HarnessReceiptExtractor.TranscriptionFor(options, new AiImage(new byte[] { 1, 2 }, "image/jpeg"), 1080));
        // Never more tiles than the budget reserves for the derivative width, at any height.
        foreach (var height in new[] { 600, 627, 628, 1512, 1513, 2160, 3000 })
            Assert.True(widened.Plan(448, height).Count <= Budget.TilesFor(1080, height), $"height {height}");
    }

    /// <summary>Opt-in (BBASKET_GEOMETRY_SAMPLES, private originals never committed): segments and calls per sample, numbers only.</summary>
    [Fact]
    public void Private_samples_plan_cost()
    {
        var folder = Environment.GetEnvironmentVariable("BBASKET_GEOMETRY_SAMPLES");
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
        var analyzer = new OpenCvReceiptGeometryAnalyzer(new ReceiptNormalizationOptions());
        var files = Directory.EnumerateFiles(folder, "original-p0.*", SearchOption.AllDirectories).Order().ToArray();
        foreach (var file in files)
        {
            using var stream = File.OpenRead(file);
            var decoded = ReceiptImageDecoder.Decode(stream, null);
            using var derivative = SKBitmap.Decode(decoded.Bytes);
            using var analysis = analyzer.Analyze(derivative);
            var geometry = analysis.Geometry;
            Assert.Equal(PageGeometryStatus.Applied, geometry.Status);
            var page = Page(derivative.Width, derivative.Height, geometry.NormalizedWidth!.Value, geometry.NormalizedHeight!.Value);
            var (normalized, current) = (ReceiptExtractorStage.Cost(page, Budget),
                ReceiptExtractorStage.Cost(new TranscriptionPage(page.Image, page.Image.Data), Budget));
            var before = ReceiptExtractionTiles.Plan(new ReceiptImage { PageIndex = 0, Data = page.Source });
            var beforeCalls = before.Sum(segment => Budget.CallsFor(Budget.TilesFor(page.Source.DerivedWidth, segment.Height)));
            output.WriteLine($"sample {Array.IndexOf(files, file)}: derivative {derivative.Width}x{derivative.Height} {current}; " +
                $"normalized {page.Source.DerivedWidth}x{page.Source.DerivedHeight} {normalized}; before G4c ({before.Count}, {beforeCalls})");
            Assert.True(normalized.Segments <= current.Segments && normalized.Calls <= current.Calls);
        }
    }

    private static TranscriptionPage Page(int derivedWidth, int derivedHeight, int normalizedWidth, int normalizedHeight)
    {
        var data = new ReceiptImageData(Guid.NewGuid(), Guid.NewGuid(), "o", "d", "image/jpeg", 1, derivedWidth, derivedHeight, 1,
            derivedWidth, derivedHeight);
        var image = new ReceiptImage { Id = Guid.NewGuid(), PageIndex = 0, Data = data };
        var source = data with { DerivedKey = Guid.NewGuid(), DerivedSha256 = "n", DerivedWidth = normalizedWidth, DerivedHeight = normalizedHeight };
        return new TranscriptionPage(image, source, Homography.Scale((double)derivedWidth / normalizedWidth,
            (double)derivedHeight / normalizedHeight), PageGeometry.CurrentVersion);
    }

    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap)) canvas.Clear(SKColors.White);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return encoded.ToArray();
    }
}

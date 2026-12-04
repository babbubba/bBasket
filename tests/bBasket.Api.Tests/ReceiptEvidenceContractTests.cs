using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Diagnostics;
using bBasket.Infrastructure.Extraction;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// EV00 (ADR-36) shared contracts: the additive canonical-evidence fields keep old checkpoints readable and unchanged
/// checkpoints byte-identical; the seams (segment provenance, tile observer, diagnostics) change no result. Synthetic data.
/// </summary>
public sealed class ReceiptEvidenceContractTests
{
    private static readonly JsonSerializerOptions Checkpoint = JsonSerializerOptions.Web;

    [Fact]
    public void Checkpoint_records_without_evidence_fields_serialize_exactly_as_before()
    {
        var fragment = new AiReceiptFragment("L1", 0, "p0s0", 1, "ARTICOLO A 1,00", "Product", new AiBoundingBox(.1m, .2m, .3m, .04m),
            nameof(AiBoxQuality.Detected));
        var line = new AiReceiptLine(1, "ARTICOLO A 1,00", "Product", null, "Unknown", null, null, "Unknown", "1.00", null, null, 0,
            ["L1"], [], null);
        Assert.Equal(["fragmentId", "pageIndex", "segmentId", "order", "rawText", "kind", "bbox", "boxQuality"], Names(fragment));
        Assert.Equal(["sequence", "rawText", "kind", "quantity", "quantitySource", "saleUnit", "unitPrice", "unitPriceSource",
            "lineAmount", "vatRate", "printedProductCode", "pageIndex", "fragmentIds", "evidence", "annotationFragmentIds"], Names(line));
    }

    [Fact]
    public void Checkpoints_written_before_the_evidence_fields_still_deserialize()
    {
        var fragment = JsonSerializer.Deserialize<AiReceiptFragment>(
            """{"fragmentId":"L1","pageIndex":0,"segmentId":"p0s0","order":1,"rawText":"ARTICOLO A 1,00","kind":"Product","bbox":null}""",
            Checkpoint)!;
        Assert.Equal("ARTICOLO A 1,00", fragment.RawText);
        Assert.Null(fragment.BoxQuality);
        Assert.Null(fragment.Role);
        Assert.Null(fragment.Cells);
        Assert.Null(fragment.TranscriberText);
        Assert.Null(fragment.RawBbox);
        Assert.Null(fragment.Provenance);
        Assert.Null(fragment.Conflicts);

        var line = JsonSerializer.Deserialize<AiReceiptLine>(
            """{"sequence":1,"rawText":"ARTICOLO A","kind":"Product","quantity":null,"quantitySource":"Unknown","saleUnit":null,"unitPrice":null,"unitPriceSource":"Unknown","lineAmount":"1.00","vatRate":null,"printedProductCode":null,"pageIndex":0,"fragmentIds":["L1"],"evidence":[]}""",
            Checkpoint)!;
        Assert.Equal("1.00", line.LineAmount);
        Assert.Null(line.AnnotationFragmentIds);
        Assert.Null(line.AmountAssociation);
    }

    [Fact]
    public void Evidence_fields_round_trip_through_the_checkpoint_json()
    {
        var fragment = new AiReceiptFragment("L2", 0, "p0s0", 2, "ARTICOLO B 2,50 A", "Product", new AiBoundingBox(.1m, .3m, .8m, .02m),
            nameof(AiBoxQuality.Refined), nameof(AiLayoutRole.TableRow), ["ARTICOLO B", "", "2,50", "A"], "ARTICOLO B",
            new AiBoundingBox(.1m, .29m, .8m, .04m),
            new AiEvidenceProvenance(AiContracts.ReceiptLayoutJson.Version, nameof(AiProviderKind.OpenRouter), 1, 2,
                nameof(AiMergeOutcome.CutKept)),
            [new AiEvidenceConflict(AiEvidenceConflictCodes.TileReadDisagreement, "ARTICOLO 8 2,50 A")]);
        var read = JsonSerializer.Deserialize<AiReceiptFragment>(JsonSerializer.Serialize(fragment, Checkpoint), Checkpoint)!;
        Assert.Equal(fragment.Cells, read.Cells);
        Assert.Equal(fragment.Conflicts, read.Conflicts);
        Assert.Equal(fragment with { Cells = read.Cells, Conflicts = read.Conflicts }, read);

        var line = new AiReceiptLine(1, "ARTICOLO B", "Product", null, "Unknown", null, null, "Unknown", "2.50", null, null, 0, ["L2"], [],
            null, nameof(AiAmountAssociation.Unverified));
        Assert.Equal(nameof(AiAmountAssociation.Unverified),
            JsonSerializer.Deserialize<AiReceiptLine>(JsonSerializer.Serialize(line, Checkpoint), Checkpoint)!.AmountAssociation);
    }

    [Fact]
    public void Segment_provenance_is_kept_on_the_evidence_without_changing_ids_tokens_or_prompt()
    {
        var layout = new AiReceiptLayout(
        [
            new AiLayoutLine("ARTICOLO A 1,00", new AiBoundingBox(.1m, .1m, .8m, .02m)),
            new AiLayoutLine("ARTICOLO B 2,50 A", null, AiBoxQuality.Estimated, AiLayoutRole.TableRow, ["ARTICOLO B", "2,50", "A"]),
            new AiLayoutLine("TOTALE 3,50", null)
        ], false);
        var provenance = new AiEvidenceProvenance(AiContracts.ReceiptLayout.Version, nameof(AiProviderKind.Sparky));
        var plain = ReceiptReferenceAssembler.Prepare(layout)!;
        var traced = ReceiptReferenceAssembler.Prepare(layout, provenance)!;
        Assert.Null(plain.Provenance);
        Assert.Equal(provenance, traced.Provenance);
        // EV01: every line carries the segment provenance; nothing else of the evidence changes (lists compared by content).
        Assert.All(plain.Fragments.Values, fragment => Assert.Null(fragment.Provenance));
        Assert.All(traced.Fragments.Values, fragment => Assert.Equal(provenance, fragment.Provenance));
        Assert.Equal(plain.Fragments.Values.Select(Shape), traced.Fragments.Values.Select(Shape));
        Assert.Equal(plain.Tokens.Values, traced.Tokens.Values);
        Assert.Equal(ReceiptReferenceAssembler.Prompt(plain), ReceiptReferenceAssembler.Prompt(traced));
    }

    [Fact]
    public async Task The_tile_observer_sees_each_parsed_and_refined_tile_and_changes_no_result()
    {
        // A 1080x1920 segment is read in two tiles of 1008 px (rows 0..1008 and 912..1920): one row per tile.
        var calls = 0;
        Task<AiResult<AiReceiptLayout>> Read(AiImage image, CancellationToken ct)
        {
            var first = calls++ % 2 == 0;
            var (top, center) = first ? (0m, 100m) : (912m, 1500m);
            return Task.FromResult(AiResult<AiReceiptLayout>.Success(new AiReceiptLayout(
                [new AiLayoutLine(first ? "ALFA" : "GAMMA", new AiBoundingBox(.1m, (center - 12 - top) / 1008, .5m, 24m / 1008))], false)));
        }

        var image = new AiImage(Jpeg(1080, 1920), "image/jpeg");
        var without = await ReceiptTranscription.ReadAsync(image, new ReceiptTranscriptionOptions(), Read, default);
        var seen = new List<(int Index, AiReceiptLayout Parsed, AiReceiptLayout Refined)>();
        var with = await ReceiptTranscription.ReadAsync(image, new ReceiptTranscriptionOptions(), Read, default,
            (index, parsed, refined) => seen.Add((index, parsed, refined)));
        Assert.Equal([0, 1], seen.Select(item => item.Index));
        Assert.Equal(["ALFA", "GAMMA"], seen.Select(item => item.Parsed.Lines.Single().Text));
        Assert.Equal(without.Value!.Lines, with.Value!.Lines);
        Assert.Equal(without.Value.Incomplete, with.Value.Incomplete);

        var whole = new AiImage(Jpeg(1536, 2048), "image/jpeg");
        var layout = new AiReceiptLayout([new AiLayoutLine("ALFA", null)], false);
        var single = new List<int>();
        var result = await ReceiptTranscription.ReadAsync(whole, new ReceiptTranscriptionOptions(),
            (_, _) => Task.FromResult(AiResult<AiReceiptLayout>.Success(layout)), default,
            (index, parsed, refined) =>
            {
                single.Add(index);
                Assert.Same(layout, parsed);
            });
        Assert.Equal([0], single);
        Assert.Equal(layout.Lines, result.Value!.Lines);
    }

    [Fact]
    public async Task Extraction_diagnostics_are_disabled_by_default()
    {
        var services = new ServiceCollection();
        services.AddReceiptExtraction();
        using var provider = services.BuildServiceProvider();
        var diagnostics = provider.GetRequiredService<IExtractionDiagnostics>();
        Assert.False(diagnostics.Enabled);
        await diagnostics.CaptureAsync(new ExtractionDiagnosticScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, 0, 0),
            ExtractionDiagnosticStages.Evidence, new { }, default);
    }

    private static string Shape(EvidenceLine fragment)
        => JsonSerializer.Serialize(fragment with { Provenance = null }) + JsonSerializer.Serialize(fragment.CellSpans);

    private static string[] Names<T>(T value)
        => [.. JsonSerializer.SerializeToElement(value, Checkpoint).EnumerateObject().Select(property => property.Name)];

    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return encoded.ToArray();
    }
}

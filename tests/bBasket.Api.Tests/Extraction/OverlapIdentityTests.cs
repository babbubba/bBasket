using System.Globalization;
using System.Text.Json;
using bBasket.Api.Tests.Extraction.Integrity;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Xunit;

namespace bBasket.Api.Tests.Extraction;

/// <summary>
/// GEO-INT R2 (docs/execution/GEO-INT-PLAN.md §2): identity of a printed row read twice, by two overlapping segments of the page
/// (ReceiptExtractionMapper) or by two overlapping tiles of a segment (ReceiptTranscription.Merge). Both sides of the risk: a row
/// read twice must count once (no double count), and two printed rows that read the same must never be fused into one (a row
/// lost in silence). A doubt is UnresolvedOverlap with incomplete coverage, never silent. The rule depends on position only, not
/// on the box quality (a refined box in one segment and an estimated one in the other). Synthetic layouts: no image, no AI.
/// </summary>
[Collection(nameof(IntegrityDatabase))]
public sealed class OverlapIdentityTests(IntegrityDatabase database)
{
    // A 2000 px page read by two segments sharing the band 912..1040 (the stage plans 128 px of overlap).
    private static readonly ReceiptSegmentGeometry Upper = new(0, 0, 2000, 0, 1040, 1);
    private static readonly ReceiptSegmentGeometry Lower = new(0, 1, 2000, 912, 1088, 1);

    [PostgresTheory]
    [InlineData(18, 3)]
    [InlineData(18, 4)]
    [InlineData(46, 3)]   // the enclosing rectangle of a row on a page tilted ~3°, as a vision model draws it
    [InlineData(46, 5)]
    [InlineData(46, 6)]
    public async Task Rows_read_by_both_segments_with_noise_between_the_calls_count_once(int height, int noise)
    {
        // Three distinct priced rows inside the shared band; the upper call draws every box `noise` px low, the lower one
        // `noise` px high.
        double[] centres = [950, 980, 1008];
        var result = await MapAsync(
            [.. centres.Select((c, i) => Row($"A{i} ARTICOLO 1,{i}0", c + noise, height))],
            [.. centres.Select((c, i) => Row($"A{i} ARTICOLO 1,{i}0", c - noise, height))]);
        Assert.True(result.Lines.Count == 3 && result.Complete, "Each printed row once, nothing to review: " + result);
    }

    [PostgresFact]
    public async Task A_segment_read_shifted_as_a_whole_is_registered_on_its_tall_rows()
    {
        // The lower call draws every box 8 px low (the transcriber's offset), more than half of a short 12 px box: the tall
        // rows still match and agree on the offset, so the short rows are matched once the offset is taken out.
        double[] centres = [930, 952, 974, 996];
        int[] heights = [28, 12, 28, 12];
        Read[] Reads(int offset) => [.. centres.Select((c, i) => Row($"B{i} ARTICOLO 2,{i}0", c + offset, heights[i])),
            Row("B9 ARTICOLO 3,00", 1012 + offset, 28)];
        var result = await MapAsync(Reads(0), Reads(8));
        Assert.True(result.Lines.Count == 5 && result.Complete, "Each printed row once, nothing to review: " + result);
    }

    [PostgresFact]
    public async Task A_refined_box_and_an_estimated_box_of_the_same_row_count_once()
    {
        // The upper tile refined the row to its glyph band; the lower call kept the model's taller estimate, 4 px off.
        var result = await MapAsync(
            [Row("PANE COMUNE KG 2,10", 980, 18, AiBoxQuality.Refined), Row("LATTE 1,29", 1010, 18, AiBoxQuality.Refined)],
            [Row("PANE COMUNE KG 2,10", 984, 46, AiBoxQuality.Estimated), Row("LATTE 1,29", 1014, 46, AiBoxQuality.Estimated)]);
        Assert.True(result.Lines.Count == 2 && result.Complete, "Box quality does not decide identity: " + result);
    }

    [PostgresTheory]
    [InlineData(24, 18, 3, true)]
    // Tall boxes of a tilted page, 10 px between the calls: the neighbour identical row is on the row too. Not provable: the
    // reads are not fused (no row lost) and the possible duplicates are flagged.
    [InlineData(30, 46, 5, false)]
    public async Task Identical_adjacent_rows_through_the_shared_band_are_never_fused(int pitch, int height, int noise, bool provable)
    {
        // E5 transposed to segments: five identical printed rows (the same article bought five times) read by both segments.
        var first = 914.0 + height / 2.0 + noise;
        var centres = Enumerable.Range(0, 5).Select(i => first + pitch * i).Where(c => c + height / 2.0 + noise < 1040).ToArray();
        var result = await MapAsync([.. centres.Select(c => Row("ACQUA NATURALE 0,50", c + noise, height))],
            [.. centres.Select(c => Row("ACQUA NATURALE 0,50", c - noise, height))]);
        Assert.True(result.Lines.Count >= centres.Length, $"{centres.Length} printed rows, none fused into another: " + result);
        if (provable) Assert.True(result.Lines.Count == centres.Length && result.Complete, "Each identical row once, nothing to review: " + result);
        else Assert.True(!result.Complete && result.Warnings.Contains("UnresolvedOverlap"), "A possible duplicate is never silent: " + result);
    }

    [PostgresFact]
    public async Task Identical_rows_closer_than_the_noise_are_never_fused_and_a_possible_duplicate_is_flagged()
    {
        // Five identical printed rows 10 px apart (8 px glyphs), the two calls 12 px apart: more than the pitch. A read lands on
        // the neighbour's print; matching one to one keeps every row, and the row left over on each side is a flagged doubt.
        var centres = Enumerable.Range(0, 5).Select(i => 950.0 + 10 * i).ToArray();
        var result = await MapAsync([.. centres.Select(c => Row("UOVO 0,30", c + 6, 8))], [.. centres.Select(c => Row("UOVO 0,30", c - 6, 8))]);
        Assert.True(result.Lines.Count >= 5, "Five printed rows, none fused into another (a row lost in silence): " + result);
        Assert.True(result.Lines.Count == 5 || (!result.Complete && result.Warnings.Contains("UnresolvedOverlap")),
            "A possible duplicate is never silent: " + result);
    }

    [PostgresFact]
    public async Task A_read_on_the_row_of_two_identical_prior_reads_is_a_flagged_doubt()
    {
        // The upper segment read two identical rows 10 px apart; the lower read one between them: which one it is cannot be told.
        var result = await MapAsync([Row("CAFFE 0,90", 950, 24), Row("CAFFE 0,90", 960, 24)], [Row("CAFFE 0,90", 955, 24)]);
        Assert.True(result.Lines.Count >= 2, "Two printed rows, none fused: " + result);
        Assert.True(!result.Complete && result.Warnings.Contains("UnresolvedOverlap"), "The doubt is flagged: " + result);
    }

    [PostgresFact]
    public async Task Two_reads_on_the_row_of_one_prior_read_are_never_fused_into_it()
    {
        // The lower segment read two identical rows 8 px apart where the upper read one: both reads claim the same prior row.
        var result = await MapAsync([Row("CAFFE 0,90", 950, 24)], [Row("CAFFE 0,90", 946, 24), Row("CAFFE 0,90", 954, 24)]);
        Assert.True(result.Lines.Count >= 2, "The lower segment printed two rows, none fused (a row lost in silence): " + result);
        Assert.True(!result.Complete && result.Warnings.Contains("UnresolvedOverlap"), "The doubt is flagged: " + result);
    }

    [PostgresFact]
    public async Task Rows_far_from_the_shared_band_with_the_same_text_are_not_a_doubt()
    {
        // The same article printed at the top of the page and in the lower segment only: two rows, nothing shared, nothing to review.
        var result = await MapAsync([Row("ACQUA 0,50", 100, 18), Row("PANE 1,00", 980, 18)],
            [Row("PANE 1,00", 982, 18), Row("ACQUA 0,50", 1500, 18)]);
        Assert.True(result.Lines.Count == 3 && result.Complete, "Three printed rows: " + result);
    }

    /// <summary>
    /// Tile merge (L-H0-jit5-a-3 on the derivative): tall boxes of a tilted page, 10 px of noise between the two tile calls, the
    /// upper tile refined one row to a short box on the other side of the cut. A neighbouring row reached by a tall box is not
    /// part of a "row split in several boxes" group, and a row whose two reads were both dropped by the cut is kept.
    /// </summary>
    [Fact]
    public void Tile_merge_keeps_every_row_when_tall_boxes_reach_the_neighbour_rows()
    {
        var upperBand = new TranscriptionBand(0, 840);
        var lowerBand = new TranscriptionBand(720, 800);
        var merged = ReceiptTranscription.Merge(
        [
            new TileLayout(upperBand, new AiReceiptLayout([
                At("A10 MELE GOLDEN 4% 4,28", 699.3, 46.1, upperBand), At("A11 SPAGHETTI 10% 4,65", 729.2, 46.1, upperBand),
                At("A12 CIOCCOLATO 22% 5,02", 759.5, 45.2, upperBand), At("A13 SPUGNE CUCINA 4% 5,39", 796.0, 24.0, upperBand, AiBoxQuality.Refined)
            ], false)),
            new TileLayout(lowerBand, new AiReceiptLayout([
                At("A12 CIOCCOLATO 22% 5,02", 749.2, 45.2, lowerBand), At("A13 SPUGNE CUCINA 4% 5,39", 779.5, 46.1, lowerBand),
                At("A14 PASSATA 10% 5,76", 809.4, 46.1, lowerBand), At("A15 ACQUA 22% 6,13", 839.3, 46.1, lowerBand)
            ], false))
        ], 1520);
        var texts = merged.Lines.Select(line => line.Text).ToArray();
        string[] rows = ["A10", "A11", "A12", "A13", "A14", "A15"];
        var show = string.Join(" | ", merged.Lines.Select(line => $"{line.Text}/{line.MergeOutcome}"));
        Assert.True(rows.All(row => texts.Count(text => text.StartsWith(row + " ", StringComparison.Ordinal)) == 1),
            "Every printed row exactly once: " + show);
    }

    [PostgresFact]
    public async Task Identical_rows_of_the_shared_band_read_16_px_apart_are_registered_on_the_unique_rows()
    {
        // Review 2026-12-10 (M1): three identical printed rows between unique ones, 14 px cells, the two calls 16 px apart (more
        // than half a box: no row matches on position alone). The unique rows give the offset; each row counts once.
        string[] texts = ["C1 PANE 1,10", "BIRRA CHIARA 33CL 1,25", "BIRRA CHIARA 33CL 1,25", "BIRRA CHIARA 33CL 1,25", "C2 LATTE 1,29", "C3 UOVA 2,40"];
        var centres = texts.Select((_, i) => 930.0 + 18 * i).ToArray();
        var result = await MapAsync([.. texts.Select((t, i) => Row(t, centres[i] + 8, 14))], [.. texts.Select((t, i) => Row(t, centres[i] - 8, 14))]);
        Assert.True(result.Lines.Count == texts.Length && result.Complete, "Each printed row once, nothing to review: " + result);
    }

    [Theory]
    [InlineData(12)]
    [InlineData(16)]
    [InlineData(-24)]
    public void Tile_merge_of_identical_rows_with_a_tile_shifted_as_a_whole_is_never_silent(int shift)
    {
        // Review 2026-12-10 (R-D), E5 between tiles: six identical printed rows 24 px apart across the overlap 720..840; the lower
        // tile draws every box `shift` px off. A copy counted twice or lost must leave the layout incomplete.
        var upperBand = new TranscriptionBand(0, 840);
        var lowerBand = new TranscriptionBand(720, 800);
        double[] centres = [708, 732, 756, 780, 804, 828];
        var merged = ReceiptTranscription.Merge(
        [
            new TileLayout(upperBand, new AiReceiptLayout([.. centres.Select(c => At("ACQUA 0,50", c, 24, upperBand))], false)),
            new TileLayout(lowerBand, new AiReceiptLayout([.. centres.Where(c => c + shift - 12 >= 720).Select(c => At("ACQUA 0,50", c + shift, 24, lowerBand))], false))
        ], 1520);
        Assert.True(merged.Lines.Count == centres.Length || merged.Incomplete,
            $"Six printed rows, {merged.Lines.Count} kept: a copy counted twice or lost is never silent.");
    }

    [Fact]
    public void Tile_merge_does_not_take_a_cell_of_another_column_for_the_same_read()
    {
        // B3: on a tilted page the amount cell of one row sits level with the description of the next. The upper tile read the
        // amount only, the lower tile the description only, both near the cut: two printed rows, both kept.
        var upperBand = new TranscriptionBand(0, 840);
        var lowerBand = new TranscriptionBand(720, 800);
        var merged = ReceiptTranscription.Merge(
        [
            new TileLayout(upperBand, new AiReceiptLayout([Cell("4,65", 760, 19, 0.78m, 0.05m, upperBand)], false)),
            new TileLayout(lowerBand, new AiReceiptLayout([Cell("A11 SPAGHETTI N.5 500G", 762, 27, 0.13m, 0.24m, lowerBand)], false))
        ], 1520);
        var texts = merged.Lines.Select(line => line.Text).ToArray();
        Assert.True(texts.Contains("4,65") && texts.Contains("A11 SPAGHETTI N.5 500G") && merged.Lines.Count == 2,
            "Two printed rows in two columns, both kept: " + string.Join(" | ", texts));
    }

    // ---- helpers ----

    private static AiLayoutLine Cell(string text, double centre, double height, decimal x, decimal width, TranscriptionBand band)
        => new(text, new AiBoundingBox(x, Round((centre - height / 2 - band.Top) / band.Height), width, Round(height / band.Height)), AiBoxQuality.Estimated);

    private sealed record Read(string Text, double Centre, double Height, AiBoxQuality Quality);

    private static Read Row(string text, double centre, double height, AiBoxQuality quality = AiBoxQuality.Estimated)
        => new(text, centre, height, quality);

    private static AiLayoutLine At(string text, double centre, double height, TranscriptionBand band, AiBoxQuality quality = AiBoxQuality.Estimated)
        => new(text, new AiBoundingBox(0.1m, Round((centre - height / 2 - band.Top) / band.Height), 0.8m, Round(height / band.Height)), quality);

    private static decimal Round(double value) => Math.Round((decimal)value, 6);

    internal sealed record Mapped(IReadOnlyList<string> Lines, bool Complete, IReadOnlyList<string> Warnings)
    {
        public override string ToString() => $"lines {Lines.Count} [{string.Join("; ", Lines)}] complete {Complete} warnings [{string.Join(',', Warnings)}]";
    }

    /// <summary>The real mapper on a disposable database (nothing saved): one priced line per read, upper segment then lower.</summary>
    private async Task<Mapped> MapAsync(Read[] upper, Read[] lower)
    {
        var connection = database.Connection ?? throw new InvalidOperationException("BBASKET_TEST_POSTGRES is required.");
        var scope = new WorkspaceScope();
        var workspace = Guid.NewGuid();
        scope.Bind(workspace);
        await using var db = new BasketDbContext(IntegrityDatabase.Options(connection), scope);
        var draft = new ReceiptDraft { Id = Guid.NewGuid(), WorkspaceId = workspace, ReceiptId = Guid.NewGuid(), Status = ReceiptDraftStatus.Processing };
        var job = new ProcessingJob { Id = Guid.NewGuid(), WorkspaceId = workspace, ReceiptId = draft.ReceiptId, ConfigurationVersion = "overlap" };
        var output = new ReceiptExtractionOutput([Observation(Upper, upper), Observation(Lower, lower)], true);
        ReceiptExtractionMapper.Apply(db, draft, job, output, DateTimeOffset.UtcNow);
        var lines = db.ReceiptLineVersions.Local.Where(row => row.SnapshotId == draft.Id).OrderBy(row => row.Sequence)
            .Select(row => $"{row.RawText}={row.PrintedAmount?.ToString(CultureInfo.InvariantCulture)}").ToArray();
        var extraction = db.ReceiptDraftExtractions.Local.Single(row => row.DraftId == draft.Id);
        var review = JsonSerializer.Deserialize<ReceiptReviewDetails>(extraction.ReviewJson, JsonSerializerOptions.Web)!;
        Assert.DoesNotContain("InvalidBoundingBox", review.Warnings); // fixture sanity: every box lies inside its segment
        return new Mapped(lines, extraction.CoverageComplete, review.Warnings);
    }

    private static ReceiptSegmentObservation Observation(ReceiptSegmentGeometry geometry, Read[] reads)
    {
        var fragments = reads.Select((read, index) => new AiReceiptFragment($"f{index}", 0, null, index, read.Text, "Product",
            new AiBoundingBox(0.1m, Round((read.Centre - read.Height / 2 - geometry.Top) / geometry.Height), 0.8m, Round(read.Height / geometry.Height)),
            read.Quality.ToString())).ToArray();
        var lines = reads.Select((read, index) => new AiReceiptLine(index, read.Text, "Product", null, "Unknown", null, null, "Unknown",
            read.Text[(read.Text.LastIndexOf(' ') + 1)..].Replace(',', '.'), null, null, 0, [$"f{index}"], [])).ToArray();
        var value = new AiReceiptExtraction(new AiReceiptMerchant(null, null, null, null, null, []),
            new AiReceiptDocument(null, null, null, null, null, null, null, []), new AiReceiptCoverage([0], false), fragments, lines, [], [], []);
        return new ReceiptSegmentObservation(geometry, value, null);
    }
}

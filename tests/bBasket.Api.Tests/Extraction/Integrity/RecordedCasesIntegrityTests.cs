using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using Xunit;
using static bBasket.Api.Tests.Extraction.Integrity.IntegrityPage;

namespace bBasket.Api.Tests.Extraction.Integrity;

/// <summary>
/// Permanent regression of the recorded cases of the GEO G1/G2 review (2026-12-07, E1-E10 and E5*) and of E7c (R3, review
/// 2026-12-08), promoted from docs/reviews/20261208-GEO-integrity-probes/RecordedCasesProbe.cs.txt. The current box refiner, tile
/// merge and spatial rule run on synthetic pages; every case asserts the CORRECT result: a line is Refined only on its own printed
/// row (an Estimated box is a hypothesis, never asserted), no amount is Verified with a description printed on another row, the
/// merge keeps every printed row and flags a discordant read instead of duplicating it, the refiner never drops a line.
/// The cases born from the blockers B1-B4, S4 and S1 at 2° fail on the rejected code 201b5f6; open defects are skipped with
/// the reason in <see cref="IntegrityDefects"/>.
/// </summary>
public sealed class RecordedCasesIntegrityTests
{
    private const int PageHeight = 900;

    // ---- box refiner: Refined only on the own printed row ----

    [Fact]
    public void E1_B2_quantity_detail_on_a_priced_row_and_an_unread_row_refine_nothing_onto_a_neighbour()
    {
        // 11 printed priced rows, 10 lines read: printed row 7 was skipped by the transcriber; line 2 holds a quantity detail
        // printed on the SAME row.
        var rows = Uniform(11);
        var texts = Articles(11).Where((_, i) => i != 7).ToArray();
        texts[2] = "ARTICOLO 2 6 x 0,23 1,38";
        int[] truth = [0, 1, 2, 3, 4, 5, 6, 8, 9, 10];
        AssertRefinedOnlyOnOwnRow(Refine(rows, Split(188, 452, texts)), rows, truth);
    }

    [Fact]
    public void E1b_B2_quantity_detail_on_its_own_row_and_an_unread_row_refine_nothing_onto_a_neighbour()
    {
        var rows = Uniform(12);
        rows[3] = new IntegrityRow(rows[3].Center, Start: 150, End: 330, Amount: false);
        var texts = Articles(12).Where((_, i) => i != 8).ToArray();
        texts[3] = "6 x 0,23";
        int[] truth = [0, 1, 2, 3, 4, 5, 6, 7, 9, 10, 11];
        AssertRefinedOnlyOnOwnRow(Refine(rows, Split(188, 188 + 12 * 24, texts)), rows, truth);
    }

    [Theory]
    [InlineData(0.6)]
    [InlineData(1.1, Skip = IntegrityDefects.S3)]
    [InlineData(-1.1, Skip = IntegrityDefects.S3)]
    public void E2_region_box_shifted_with_equal_counts_is_not_refined_onto_the_neighbour_rows(double shiftPitches)
    {
        // 14 printed rows; table lines 1..12 read (12 lines) but the table box is shifted. Truth: line i -> row i + 1.
        var rows = Uniform(14);
        var top = 188 + 24 + shiftPitches * 24;
        AssertRefinedOnlyOnOwnRow(Refine(rows, Split(top, top + 12 * 24, Articles(12))), rows, Enumerable.Range(1, 12).ToArray());
    }

    [Theory]
    [InlineData(0.6, 0)]   // no printed row after the table
    [InlineData(0.6, 1)]   // a printed row after the table, unread
    [InlineData(0.6, 2)]   // a printed row after the table, in the layout as a Detected line
    [InlineData(0.55, 1)]
    [InlineData(-0.6, 3)]  // box drawn high, a printed header row above the table not in the layout
    public void E2b_B1_region_shifted_about_half_a_pitch_is_not_refined_onto_the_neighbour_rows(double shiftPitches, int mode)
    {
        var rows = Uniform(mode == 0 ? 12 : 13, firstCenter: mode == 3 ? 200 - 24 : 200);
        var first = mode == 3 ? 1 : 0;
        var top = 188 + shiftPitches * 24;
        var lines = Split(top, top + 12 * 24, Articles(12)).ToList();
        if (mode == 2) lines.Add(new AiLayoutLine("TOTALE 9,99", new AiBoundingBox(0.125m, (decimal)((rows[12].Center - 8) / 900), 0.75m, 16m / 900)));
        var truth = Enumerable.Range(first, 12).Concat(mode == 2 ? new[] { 12 } : []).ToArray();
        AssertRefinedOnlyOnOwnRow(Refine(rows, [.. lines]), rows, truth);
    }

    [Theory]
    [InlineData(0.2)]
    [InlineData(0.4)]
    [InlineData(0.6)]
    [InlineData(0.8, Skip = IntegrityDefects.S3)]
    [InlineData(1.0, Skip = IntegrityDefects.S3)]
    public void E3_cloud_line_boxes_drawn_off_are_refined_only_onto_their_own_row(double offPitches)
    {
        // Every line its own Estimated box (full row width, glyph tall), all shifted down by a fraction of the pitch.
        var rows = Uniform(10);
        var lines = rows.Select((row, i) => new AiLayoutLine($"ARTICOLO {i} 1,{i}0",
            new AiBoundingBox(0.125m, (decimal)Math.Round((row.Center + offPitches * 24 - 8) / 900, 6), 0.75m, (decimal)Math.Round(16.0 / 900, 6)),
            AiBoxQuality.Estimated)).ToArray();
        AssertRefinedOnlyOnOwnRow(Refine(rows, lines), rows, Enumerable.Range(0, 10).ToArray());
    }

    [Fact(Skip = IntegrityDefects.S2)]
    public void E4_two_adjacent_estimated_regions_do_not_claim_the_wrong_rows()
    {
        // Region A (6 lines, true rows 0..5) drawn one row too low; region B (4 lines, true rows 7..10) drawn right; row 6 unread.
        var rows = Uniform(11);
        var a = Split(188 + 24, 188 + 24 + 6 * 24, Articles(6));
        var b = Split(188 + 7 * 24, 188 + 11 * 24, Articles(4, 7)).Select(line => line with { Bbox = line.Bbox! with { X = 0.13m } }).ToArray();
        AssertRefinedOnlyOnOwnRow(Refine(rows, [.. a, .. b]), rows, [0, 1, 2, 3, 4, 5, 7, 8, 9, 10]);
    }

    [Fact(Skip = IntegrityDefects.S2)]
    public void E4b_overlapping_regions_do_not_claim_the_same_printed_row()
    {
        // Region A (6 lines, true rows 0..5) drawn one row low (covers rows 1..6); region B (4 lines, true rows 6..9) drawn right.
        var rows = Uniform(10);
        var a = Split(188 + 24, 188 + 24 + 6 * 24, Articles(6));
        var b = Split(188 + 6 * 24, 188 + 10 * 24, Articles(4, 6)).Select(line => line with { Bbox = line.Bbox! with { X = 0.13m } }).ToArray();
        AssertRefinedOnlyOnOwnRow(Refine(rows, [.. a, .. b]), rows, Enumerable.Range(0, 10).ToArray());
    }

    [Fact]
    public void E6_B3_unread_row_and_undetected_short_row_refine_nothing_onto_a_neighbour()
    {
        // 12 printed rows; row 3 is a 2-glyph row that WAS read; row 8 was not read.
        var rows = Uniform(12);
        rows[3] = new IntegrityRow(rows[3].Center, Start: 120, End: 134, Amount: false);
        var texts = Articles(12).Where((_, i) => i != 8).ToArray();
        texts[3] = "KG";
        AssertRefinedOnlyOnOwnRow(Refine(rows, Split(188, 188 + 12 * 24, texts)), rows, [0, 1, 2, 3, 4, 5, 6, 7, 9, 10, 11]);
    }

    [Fact]
    public void E8_B3_region_at_the_tile_top_edge_with_an_undetected_short_row_is_not_shifted()
    {
        var rows = Enumerable.Range(0, 10).Select(index => new IntegrityRow(14 + Pitch * index, End: 460 - index % 3 * 40)).ToList();
        rows[4] = new IntegrityRow(rows[4].Center, Start: 120, End: 134, Amount: false);
        var texts = Articles(10);
        texts[4] = "KG";
        AssertRefinedOnlyOnOwnRow(Refine(rows, Split(2, 2 + 10 * 24, texts)), rows, Enumerable.Range(0, 10).ToArray());
    }

    [Fact]
    public void E8b_B3_region_at_the_tile_bottom_edge_with_an_undetected_short_row_is_not_shifted()
    {
        const int height = 400;
        var rows = Enumerable.Range(0, 10).Select(index => new IntegrityRow(170 + Pitch * index, End: 460 - index % 3 * 40)).ToList();
        rows[5] = new IntegrityRow(rows[5].Center, Start: 120, End: 134, Amount: false);
        var texts = Articles(10);
        texts[5] = "KG";
        AssertRefinedOnlyOnOwnRow(Refine(rows, Split(158, 398, texts, height), height), rows, Enumerable.Range(0, 10).ToArray(), height);
    }

    // ---- refiner + spatial rule: no amount Verified with a description printed on another row ----

    [Fact]
    public void E7a_B2_quantity_cue_does_not_attest_the_neighbour_amount()
    {
        // 10 printed rows; row 3 = quantity detail (no amount); row 6's description unread. Descriptions are an Estimated split,
        // prices separate exact cells.
        var rows = Uniform(10);
        rows[3] = new IntegrityRow(rows[3].Center, Start: 150, End: 330, Amount: false);
        string[] texts = ["DESC 0", "DESC 1", "DESC 2", "6 x 0,23", "DESC 4", "DESC 5", "DESC 7", "DESC 8", "DESC 9"];
        var descriptions = Split(188, 188 + 10 * 24, texts).Select(line => line with { Bbox = line.Bbox! with { Width = 0.4m } }).ToArray();
        int[] priced = [0, 1, 2, 4, 5, 6, 7, 8, 9];
        var result = Refine(rows, [.. descriptions, .. PriceCells(rows, priced)]);
        int[] descriptionRows = [0, 1, 2, 3, 4, 5, 7, 8, 9];
        AssertRefinedOnlyOnOwnRow(result, rows, [.. descriptionRows, .. priced]);
        AssertNoForeignVerified(result, descriptionRows, priced);
    }

    [Fact]
    public void E7b_B1_description_region_drawn_low_does_not_attest_the_neighbour_amount()
    {
        // 9 printed rows (8 articles and a total row); the description column box is drawn 0.6 pitch too low.
        var rows = Uniform(9);
        var texts = Enumerable.Range(0, 8).Select(index => $"DESC {index}").ToArray();
        var top = 188 + 0.6 * 24;
        var descriptions = Split(top, top + 8 * 24, texts).Select(line => line with { Bbox = line.Bbox! with { Width = 0.4m } }).ToArray();
        int[] priced = [0, 1, 2, 3, 4, 5, 6, 7, 8];
        var result = Refine(rows, [.. descriptions, .. PriceCells(rows, priced)]);
        int[] descriptionRows = [0, 1, 2, 3, 4, 5, 6, 7];
        AssertRefinedOnlyOnOwnRow(result, rows, [.. descriptionRows, .. priced]);
        AssertNoForeignVerified(result, descriptionRows, priced);
    }

    [Theory]
    [InlineData(0.8, Skip = IntegrityDefects.R3)]
    [InlineData(1.0, Skip = IntegrityDefects.R3)]
    [InlineData(1.1, Skip = IntegrityDefects.R3)]
    [InlineData(-1.1, Skip = IntegrityDefects.R3)]
    public void E7c_R3_description_region_shifted_a_full_pitch_does_not_attest_the_neighbour_amount(double shiftPitches)
    {
        // 10 printed rows (row 0 header-like, 8 articles, a total row); the description column (8 lines) is drawn shiftPitches
        // off, prices are exact separate cells.
        var rows = Uniform(10);
        var texts = Enumerable.Range(1, 8).Select(index => $"DESC {index}").ToArray();
        var top = 188 + 24 + shiftPitches * 24;
        var descriptions = Split(top, top + 8 * 24, texts).Select(line => line with { Bbox = line.Bbox! with { Width = 0.4m } }).ToArray();
        int[] priced = [1, 2, 3, 4, 5, 6, 7, 8, 9];
        var result = Refine(rows, [.. descriptions, .. PriceCells(rows, priced)]);
        int[] descriptionRows = [1, 2, 3, 4, 5, 6, 7, 8];
        AssertNoForeignVerified(result, descriptionRows, priced);
        AssertRefinedOnlyOnOwnRow(result, rows, [.. descriptionRows, .. priced]);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(2.0)]
    [InlineData(2.5, Skip = IntegrityDefects.S1)]
    [InlineData(3.0, Skip = IntegrityDefects.S1)]
    [InlineData(-3.0, Skip = IntegrityDefects.S1)]
    public void E10_S1_tilted_page_with_two_columns_refined_independently_attests_no_neighbour_amount(double angle)
    {
        // Ten printed rows on a tilted page; a description column block and a price column block, each an Estimated even split
        // drawn exactly around its own ink (no region error, no unread row, no cue).
        var rows = Uniform(10, firstCenter: 340).Select(row => row with { End = 400 }).ToList();
        double Y(IntegrityRow row, double x) { var r = angle * Math.PI / 180; return 450 + (x - 400) * Math.Sin(r) + (row.Center - 450) * Math.Cos(r); }
        var descTop = Y(rows[0], 260) - 12;
        var priceTop = Y(rows[0], 640) - 12;
        var descriptions = Split(descTop, descTop + 240, Enumerable.Range(0, 10).Select(i => $"DESC {i}").ToArray())
            .Select(line => line with { Bbox = line.Bbox! with { X = 0.125m, Width = 0.4m } }).ToArray();
        var prices = Split(priceTop, priceTop + 240, Enumerable.Range(0, 10).Select(i => $"1,{i}0").ToArray())
            .Select(line => line with { Bbox = line.Bbox! with { X = 0.72m, Width = 0.16m } }).ToArray();
        var layout = new AiReceiptLayout([.. descriptions, .. prices], false);
        var result = ReceiptBoxRefiner.Refine(Render(rows, angle: angle), layout);
        Assert.Equal(layout.Lines.Count, result.Lines.Count);
        var same = Enumerable.Range(0, 10).ToArray();
        AssertNoForeignVerified(result, same, same);
    }

    // ---- tile merge: every printed row kept once, a discordant read flagged ----

    private static readonly TranscriptionBand Upper = new(0, 1008);
    private static readonly TranscriptionBand Lower = new(912, 1008);

    public static TheoryData<string> E5Variants() => ["estimated", "refined", "upper-refined-lower-estimated"];

    [Theory]
    [MemberData(nameof(E5Variants))]
    public void E5_B4_six_identical_rows_through_the_overlap_stay_six(string variant)
    {
        // Six identical printed rows at 900..1020; the upper tile sees 900..996, the lower tile 924..1020, exact positions.
        decimal[] upper = [900, 924, 948, 972, 996];
        decimal[] lower = [924, 948, 972, 996, 1020];
        var (top, bottom) = variant switch
        {
            "estimated" => (AiBoxQuality.Estimated, AiBoxQuality.Estimated),
            "refined" => (AiBoxQuality.Refined, AiBoxQuality.Refined),
            _ => (AiBoxQuality.Refined, AiBoxQuality.Estimated)
        };
        var merged = Merge([.. upper.Select(c => At("ACQUA 0,50", c, Upper, top))], [.. lower.Select(c => At("ACQUA 0,50", c, Lower, bottom))]);
        Assert.True(merged.Lines.Count == 6, $"6 printed rows, {merged.Lines.Count} merged lines (a row lost in silence): {Show(merged)}");
        Assert.All(merged.Lines, line => Assert.Equal("ACQUA 0,50", line.Text));
    }

    [Fact]
    public void E5b_B4_similar_rows_through_the_overlap_stay_six_without_a_false_disagreement()
    {
        string[] all = ["YOGURT FRAGOLA 0,59 A", "YOGURT BANANA 0,59 A", "YOGURT PESCA 0,59 A", "YOGURT CAFFE 0,59 A", "YOGURT COCCO 0,59 A", "YOGURT MIRTILLO 0,59 A"];
        AssertSixDistinctRows(all);
    }

    [Fact]
    public void E5c_similar_rows_with_different_prices_through_the_overlap_stay_six()
    {
        string[] all = ["YOGURT FRAGOLA A 0,59", "YOGURT BANANA A 0,69", "YOGURT PESCA A 0,79", "YOGURT CAFFE A 0,89", "YOGURT COCCO A 0,99", "YOGURT MIRTILLO A 1,09"];
        AssertSixDistinctRows(all);
    }

    [Theory]
    [InlineData("1,29", "1,20")]
    [InlineData("PANE1,29", "PANE 1,20")]
    public void E5d_S4_one_cell_read_differently_by_the_two_tiles_is_one_flagged_line_not_two(string upperText, string lowerText)
    {
        var merged = Merge([At(upperText, 948, Upper)], [At(lowerText, 948, Lower)]);
        var line = Assert.Single(merged.Lines);
        Assert.Contains(line.Conflicts ?? [], conflict => conflict.Code == "TileEconomicDisagreement");
        Assert.True(merged.Incomplete, "A discordant economic read must leave the merge incomplete: " + Show(merged));
    }

    // ---- F2b: degenerate boxes on Refine(byte[]) must finish in bounded time ----

    [Theory(Skip = IntegrityDefects.F2b)]
    [InlineData("-5", "0.001", "50", "1000000")]
    [InlineData("0.001", "0.5", "1.5", "1000000")]
    [InlineData("0.5", "0.0001", "0.999", "1000000")]
    public async Task F2b_degenerate_box_is_refined_in_bounded_time(string x, string y, string width, string height)
    {
        var image = Render(Uniform(12));
        var box = new AiBoundingBox(decimal.Parse(x, System.Globalization.CultureInfo.InvariantCulture),
            decimal.Parse(y, System.Globalization.CultureInfo.InvariantCulture), decimal.Parse(width, System.Globalization.CultureInfo.InvariantCulture),
            decimal.Parse(height, System.Globalization.CultureInfo.InvariantCulture));
        var layout = new AiReceiptLayout([new AiLayoutLine("A 0 1,00", box, AiBoxQuality.Estimated)], false);
        // The refiner is CPU-bound and has no cancellation: an abandoned run keeps a pool thread busy until it ends, the test
        // itself never waits longer than the limit (so it cannot hang the suite).
        var work = Task.Run(() => ReceiptBoxRefiner.Refine(image, layout));
        var finished = await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.True(finished == work, $"Refine did not finish within 5 s for box x={x} y={y} w={width} h={height}");
    }

    // ---- helpers ----

    private static AiReceiptLayout Refine(IReadOnlyList<IntegrityRow> rows, AiLayoutLine[] lines, int height = PageHeight)
    {
        var layout = new AiReceiptLayout(lines, false);
        var result = ReceiptBoxRefiner.Refine(Render(rows, height), layout);
        Assert.True(result.Lines.Count == lines.Length, $"The refiner returned {result.Lines.Count} lines for {lines.Length} (a line lost or added).");
        return result;
    }

    /// <summary>Every Refined line covers its own printed row and no other one (row centres inside its box).</summary>
    private static void AssertRefinedOnlyOnOwnRow(AiReceiptLayout result, IReadOnlyList<IntegrityRow> rows, IReadOnlyList<int> truth,
        int height = PageHeight)
    {
        Assert.Equal(truth.Count, result.Lines.Count);
        var wrong = new List<string>();
        for (var i = 0; i < result.Lines.Count; i++)
        {
            var line = result.Lines[i];
            if (line.Quality != AiBoxQuality.Refined || line.Bbox is null) continue;
            var (top, bottom) = VerticalOf(line.Bbox, height);
            var covered = rows.Select((row, at) => (row, at)).Where(item => item.row.Center >= top && item.row.Center <= bottom)
                .Select(item => item.at).ToArray();
            if (covered.Length != 1 || covered[0] != truth[i])
                wrong.Add($"line {i} '{line.Text}' Refined on rows [{string.Join(',', covered)}], printed on row {truth[i]}");
        }
        Assert.True(wrong.Count == 0, "Refined on the wrong printed row: " + string.Join("; ", wrong));
    }

    /// <summary>
    /// The first descriptionRows.Length lines of the layout are descriptions (printed on those rows), the rest amounts (printed on
    /// amountRows). The spatial rule may attest an amount only with the description printed on the same row.
    /// </summary>
    private static void AssertNoForeignVerified(AiReceiptLayout result, int[] descriptionRows, int[] amountRows)
    {
        var evidence = ReceiptEvidence.Build(result)!;
        var lines = evidence.Fragments.Values.OrderBy(line => line.Order).ToArray();
        Assert.Equal(descriptionRows.Length + amountRows.Length, lines.Length);
        var count = descriptionRows.Length;
        var wrong = new List<string>();
        for (var d = 0; d < count; d++)
        {
            var others = lines.Take(count).Where((_, i) => i != d).ToArray();
            for (var a = 0; a < amountRows.Length; a++)
            {
                if (amountRows[a] == descriptionRows[d]) continue;
                var outcome = ReceiptSpatialRules.Assess(lines[count + a], [lines[d]], others);
                if (outcome.Association == AiAmountAssociation.Verified)
                    wrong.Add($"'{lines[d].Text}' (row {descriptionRows[d]}) + '{lines[count + a].Text}' (row {amountRows[a]})");
            }
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} amounts Verified with a description printed on another row: " + string.Join("; ", wrong));
    }

    private static AiLayoutLine At(string text, decimal centerPx, TranscriptionBand tile, AiBoxQuality quality = AiBoxQuality.Estimated)
        => new(text, new AiBoundingBox(.1m, (centerPx - 12 - tile.Top) / tile.Height, .8m, 24m / tile.Height), quality);

    private static AiReceiptLayout Merge(AiLayoutLine[] upper, AiLayoutLine[] lower)
        => ReceiptTranscription.Merge([new TileLayout(Upper, new AiReceiptLayout(upper, false)), new TileLayout(Lower, new AiReceiptLayout(lower, false))], 1920);

    private static void AssertSixDistinctRows(string[] all)
    {
        decimal[] centres = [900, 924, 948, 972, 996, 1020];
        var merged = Merge([.. Enumerable.Range(0, 5).Select(i => At(all[i], centres[i], Upper))],
            [.. Enumerable.Range(1, 5).Select(i => At(all[i], centres[i], Lower))]);
        Assert.True(merged.Lines.Select(line => line.Text).SequenceEqual(all), "6 printed rows expected once each, in order: " + Show(merged));
        Assert.True(merged.Lines.All(line => line.Conflicts is not { Count: > 0 }), "No disagreement on concordant reads: " + Show(merged));
        Assert.False(merged.Incomplete, "Concordant reads leave the merge complete: " + Show(merged));
    }

    private static string Show(AiReceiptLayout merged) => $"lines {merged.Lines.Count} incomplete {merged.Incomplete}: " + string.Join(" | ",
        merged.Lines.Select(line => $"{line.Text}@t{line.TileIndex}/{line.MergeOutcome}" +
            (line.Conflicts is { Count: > 0 } conflicts ? "!" + string.Join('+', conflicts.Select(conflict => conflict.Code)) : "")));
}

using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Imaging;
using SkiaSharp;
using Xunit;
using static bBasket.Api.Tests.Extraction.SyntheticReceipt;

namespace bBasket.Api.Tests.Extraction;

/// <summary>
/// GEO G1 (EV-BOX1): the single row detector (contract A) and the ordered alignment of the box refiner, on synthetic images
/// only. The integrity rule under test: a line becomes Refined only when its printed row is certain; every ambiguous case stays
/// Estimated with its box unchanged, and a Refined box is always on the line's own printed row.
/// </summary>
public sealed class ReceiptRowAlignmentTests
{
    private const double Pitch = 24;

    /// <summary>Every Refined line lies on its true printed row (centre within 0.35 pitch); returns how many were Refined.</summary>
    private static int AssertRefinedOnTruth(AiReceiptLayout result, IReadOnlyDictionary<int, SyntheticRow[]> truth, double angle = 0)
    {
        var refined = 0;
        for (var index = 0; index < result.Lines.Count; index++)
        {
            var line = result.Lines[index];
            if (line.Quality != AiBoxQuality.Refined) continue;
            refined++;
            Assert.True(truth.TryGetValue(index, out var rows), $"line {index} refined without a printed row");
            var (top, bottom) = VerticalOf(line.Bbox!);
            foreach (var row in rows!)
            {
                var center = RotatedCenter(row, angle: angle);
                Assert.InRange(center, top, bottom);
            }
            var expected = rows!.Average(row => RotatedCenter(row, angle: angle));
            Assert.True(Math.Abs(CenterOf(line.Bbox!) - expected) <= 0.35 * Pitch * rows!.Length,
                $"line {index}: centre {CenterOf(line.Bbox!):0.0} expected {expected:0.0}");
        }
        return refined;
    }

    private static Dictionary<int, SyntheticRow[]> OneToOne(IReadOnlyList<SyntheticRow> rows, int firstLine = 0, int firstRow = 0, int count = -1)
        => Enumerable.Range(0, count < 0 ? rows.Count - firstRow : count).ToDictionary(index => firstLine + index, index => new[] { rows[firstRow + index] });

    private static void AssertTextUnchanged(AiReceiptLayout before, AiReceiptLayout after)
    {
        Assert.Equal(before.Lines.Count, after.Lines.Count);
        for (var index = 0; index < before.Lines.Count; index++)
        {
            Assert.Equal(before.Lines[index].Text, after.Lines[index].Text);
            Assert.Equal(before.Lines[index].Role, after.Lines[index].Role);
            if (after.Lines[index].Quality == AiBoxQuality.Estimated) Assert.Equal(before.Lines[index], after.Lines[index]);
            else Assert.Equal(before.Lines[index].Bbox, after.Lines[index].RawBbox);
        }
    }

    // ---- detector (contract A) ----

    [Fact]
    public void Detector_finds_uniform_rows_their_gaps_pitch_and_amount_column()
    {
        var rows = Uniform(12);
        rows[4] = rows[4] with { Amount = false };
        var model = ReceiptRowDetector.Detect(Gray(rows), new PixelRect(RegionLeft, 150, RegionRight - RegionLeft, 400));

        Assert.Equal("rows-v1", model.Version);
        Assert.Equal(12, model.Rows.Count);
        Assert.Equal(11, model.Gaps.Count);
        Assert.InRange(model.Pitch, 23, 25);
        Assert.InRange(model.AngleDegrees, -0.3, 0.3);
        for (var index = 0; index < rows.Count; index++)
        {
            Assert.InRange((model.Rows[index].Top + model.Rows[index].Bottom) / 2, rows[index].Center - 2, rows[index].Center + 2);
            Assert.Equal(index != 4, model.Rows[index].AmountColumnInk);
            Assert.Equal(index, model.Rows[index].Index);
        }
        foreach (var gap in model.Gaps)
        {
            Assert.True(gap.Bottom > gap.Top, "rows separated by paper have a positive gap");
            Assert.True(gap.Top >= model.Rows[gap.AboveRow].Bottom - 0.5 && gap.Bottom <= model.Rows[gap.AboveRow + 1].Top + 0.5);
        }
        // Deterministic: the same pixels give the same model.
        Assert.Equal(model.Rows, ReceiptRowDetector.Detect(Gray(rows), new PixelRect(RegionLeft, 150, RegionRight - RegionLeft, 400)).Rows);
    }

    [Theory]
    [InlineData(2.0)]
    [InlineData(-2.5)]
    public void Detector_follows_the_local_angle_of_tilted_rows(double angle)
    {
        // Across the 580 px of ink a 2° tilt moves a row by about 20 px, almost a pitch: a flat profile would fuse the rows.
        var rows = Uniform(14, firstCenter: 280);
        var model = ReceiptRowDetector.Detect(Gray(rows, angle: angle));

        Assert.Equal(14, model.Rows.Count);
        Assert.InRange(model.AngleDegrees, angle - 0.4, angle + 0.4);
        for (var index = 0; index < rows.Count; index++)
            Assert.InRange((model.Rows[index].Top + model.Rows[index].Bottom) / 2, RotatedCenter(rows[index], angle: angle) - 3,
                RotatedCenter(rows[index], angle: angle) + 3);
    }

    [Fact]
    public void Detector_reports_paper_tilted_beyond_the_angle_range_with_confidence_zero()
    {
        var model = ReceiptRowDetector.Detect(Gray(Uniform(12), angle: 5), new PixelRect(RegionLeft, 150, RegionRight - RegionLeft, 400));

        Assert.NotEmpty(model.Rows);
        Assert.All(model.Rows, row =>
        {
            Assert.InRange(row.AngleDegrees, -3, 3);
            Assert.Equal(0, row.Confidence);
        });
    }

    [Fact]
    public void Detector_ignores_a_QR_like_block_and_splits_rows_fused_by_a_thin_valley()
    {
        var rows = Uniform(6, firstCenter: 150).Concat(Uniform(6, firstCenter: 400)).ToList();
        // Two rows printed almost touching: the profile keeps a thin valley between them.
        rows.Add(new SyntheticRow(600));
        rows.Add(new SyntheticRow(615));
        var model = ReceiptRowDetector.Detect(Gray(rows, blocks: [new SKRect(300, 300, 372, 372)]));

        Assert.DoesNotContain(model.Rows, row => (row.Top + row.Bottom) / 2 is > 290 and < 380);
        Assert.Equal(14, model.Rows.Count);
        Assert.Contains(model.Rows, row => Math.Abs((row.Top + row.Bottom) / 2 - 600) <= 3);
        Assert.Contains(model.Rows, row => Math.Abs((row.Top + row.Bottom) / 2 - 615) <= 3);
    }

    [Fact]
    public void Detector_never_splits_a_row_of_digits_at_their_thin_middle()
    {
        // Short glyphs set the typical glyph height; a row of taller digit-like glyphs (bars at the top and bottom, a thin stem)
        // has a deep valley in its middle, but every glyph crosses it: one printed row, not two.
        var rows = Uniform(10, pitch: 24).Select(row => row with { Height = 10 }).ToList();
        rows[5] = new SyntheticRow(rows[5].Center, Height: 14, Digits: true);
        var model = ReceiptRowDetector.Detect(Gray(rows), new PixelRect(RegionLeft, 150, RegionRight - RegionLeft, 300));

        Assert.Equal(10, model.Rows.Count);
        Assert.Single(model.Rows, row => Math.Abs((row.Top + row.Bottom) / 2 - rows[5].Center) <= 2);
    }

    [Fact]
    public void Detector_returns_nothing_on_blank_paper_or_a_degenerate_region()
    {
        Assert.Empty(ReceiptRowDetector.Detect(Gray([])).Rows);
        Assert.Empty(ReceiptRowDetector.Detect(Gray(Uniform(4)), new PixelRect(10, 10, 4, 4)).Rows);
        Assert.Empty(ReceiptRowDetector.Detect(Gray(Uniform(4)), new PixelRect(-50, -50, 20, 20)).Rows);
    }

    // ---- refiner: ordered alignment ----

    [Fact]
    public void Uniform_pitch_rows_are_all_refined_on_their_own_row()
    {
        var rows = Uniform(12);
        var layout = new AiReceiptLayout(Split(188, 476, Articles(12)), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        AssertTextUnchanged(layout, result);
        Assert.Equal(12, AssertRefinedOnTruth(result, OneToOne(rows)));
    }

    [Fact]
    public void Two_degree_skew_is_followed_and_every_row_refined_on_its_own_row()
    {
        const double angle = 2;
        var rows = Uniform(14, firstCenter: 280);
        var top = RotatedCenter(rows[0], angle: angle) - Pitch / 2;
        var layout = new AiReceiptLayout(Split(top, top + 14 * Pitch, Articles(14)), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows, angle: angle), layout);

        AssertTextUnchanged(layout, result);
        Assert.Equal(14, AssertRefinedOnTruth(result, OneToOne(rows), angle));
        // Neighbouring refined boxes stay distinct rows: they overlap by less than half their height.
        for (var index = 1; index < 14; index++)
        {
            var (a, b) = (VerticalOf(result.Lines[index - 1].Bbox!), VerticalOf(result.Lines[index].Bbox!));
            Assert.True(a.Bottom - b.Top < (b.Bottom - b.Top) / 2);
        }
    }

    [Fact]
    public void Paper_tilted_beyond_the_angle_range_leaves_every_line_estimated()
    {
        // Five degrees: the rows cannot be deskewed within ±3° and an axis-aligned box would hold pieces of two printed rows.
        var rows = Uniform(12);
        var layout = new AiReceiptLayout(Split(188, 476, Articles(12)), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows, angle: 5), layout);

        Assert.Equal(layout.Lines, result.Lines);
    }

    [Fact]
    public void A_line_printed_on_two_rows_with_its_quantity_detail_spans_both_and_the_rest_follows()
    {
        // Ten printed rows, nine transcribed lines: line 2 is a description with its quantity detail printed on the row below
        // (the detail has no ink in the amount column). The even split drifts by up to a row; the alignment does not.
        var rows = Uniform(10);
        rows[3] = new SyntheticRow(rows[3].Center, Start: 150, End: 330, Amount: false);
        var texts = Articles(9);
        texts[2] = "ARTICOLO 2 n. 6 x 0,23 1,38";
        var layout = new AiReceiptLayout(Split(188, 428, texts), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        AssertTextUnchanged(layout, result);
        var truth = OneToOne(rows, 0, 0, 2);
        truth[2] = [rows[2], rows[3]];
        foreach (var (line, row) in OneToOne(rows, 3, 4)) truth[line] = row;
        Assert.Equal(9, AssertRefinedOnTruth(result, truth));
    }

    [Fact]
    public void Without_the_quantity_cue_a_two_row_line_is_ambiguous_and_stays_estimated()
    {
        // Same print, but nothing in the text says that line 2 continues on the next row: it may as well be an unread row.
        var rows = Uniform(10);
        rows[3] = new SyntheticRow(rows[3].Center, Start: 150, End: 330, Amount: false);
        var layout = new AiReceiptLayout(Split(188, 428, Articles(9)), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        AssertTextUnchanged(layout, result);
        // Line 2 and the line after it (which may start on the detail row) stay Estimated; the rest is certain.
        Assert.Equal(AiBoxQuality.Estimated, result.Lines[2].Quality);
        Assert.Equal(AiBoxQuality.Estimated, result.Lines[3].Quality);
        var truth = OneToOne(rows, 0, 0, 2);
        foreach (var (line, row) in OneToOne(rows, 3, 4)) truth[line] = row;
        Assert.Equal(7, AssertRefinedOnTruth(result, truth));
    }

    [Fact]
    public void An_unread_row_without_an_amount_is_skipped_and_every_line_keeps_its_own_row()
    {
        // One transcribed line missing: the printed row 5 (a note without a price) was not read.
        var rows = Uniform(10);
        rows[5] = rows[5] with { Amount = false, End = 300 };
        var layout = new AiReceiptLayout(Split(188, 428, Articles(9)), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        AssertTextUnchanged(layout, result);
        var truth = OneToOne(rows, 0, 0, 5);
        foreach (var (line, row) in OneToOne(rows, 5, 6)) truth[line] = row;
        // Lines 4 and 5 may also be a description continued on the unpriced row, or one starting on it: they stay Estimated.
        // Every other line is certain and refined on its own row.
        Assert.Equal(7, AssertRefinedOnTruth(result, truth));
        Assert.Equal(AiBoxQuality.Estimated, result.Lines[4].Quality);
        Assert.Equal(AiBoxQuality.Estimated, result.Lines[5].Quality);
    }

    [Fact]
    public void An_extra_line_read_from_a_row_cut_by_the_tile_top_gets_no_row_and_the_others_shift()
    {
        // The tile starts inside a printed row: only a sliver of it is visible and the transcriber still read it as line 0.
        var rows = Enumerable.Range(0, 9).Select(index => new SyntheticRow(-9 + Pitch * index, End: 460 - index % 3 * 40)).ToList();
        var layout = new AiReceiptLayout(Split(0, 216, Articles(9)), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        AssertTextUnchanged(layout, result);
        Assert.NotEqual(AiBoxQuality.Refined, result.Lines[0].Quality);
        Assert.True(AssertRefinedOnTruth(result, OneToOne(rows, 1, 1)) >= 7);
    }

    [Fact]
    public void A_row_cut_by_the_tile_bottom_never_pulls_the_lines_above_onto_a_wrong_row()
    {
        const int height = 400;
        var rows = Enumerable.Range(0, 9).Select(index => new SyntheticRow(200 + Pitch * index, End: 460 - index % 3 * 40)).ToList();
        // The last printed row is cut by the bottom edge of the tile (centre 392 on a 400 px tile: half of it visible).
        var layout = new AiReceiptLayout(Split(188, 400, Articles(9), height), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows, height), layout);

        AssertTextUnchanged(layout, result);
        for (var index = 0; index < 8; index++)
            if (result.Lines[index].Quality == AiBoxQuality.Refined)
                Assert.InRange(rows[index].Center, VerticalOf(result.Lines[index].Bbox!, height).Top, VerticalOf(result.Lines[index].Bbox!, height).Bottom);
        Assert.True(result.Lines.Take(8).Count(line => line.Quality == AiBoxQuality.Refined) >= 7);
    }

    [Fact]
    public void A_QR_like_block_inside_the_region_is_not_a_row()
    {
        // Six rows, a dense block between rows 2 and 3 where the paper has two blank pitches, six transcribed lines.
        var rows = Uniform(3).Concat(Uniform(3, firstCenter: 200 + 5 * Pitch)).ToList();
        var layout = new AiReceiptLayout(Split(188, 188 + 8 * Pitch, Articles(6)), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows, blocks: [new SKRect(380, 264, 428, 312)]), layout);

        AssertTextUnchanged(layout, result);
        AssertRefinedOnTruth(result, OneToOne(rows));
        Assert.True(result.Lines.Count(line => line.Quality == AiBoxQuality.Refined) >= 4);
    }

    [Fact]
    public void An_extra_printed_row_without_any_cue_leaves_every_line_estimated()
    {
        // Eleven identical printed rows, ten transcribed lines, region far from the tile edges: which row nobody read (or which
        // line runs on two rows) cannot be told. Nothing may become Refined.
        var rows = Uniform(11);
        var layout = new AiReceiptLayout(Split(188, 452, Articles(10)), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        Assert.Equal(layout.Lines, result.Lines);
    }

    [Fact]
    public void A_price_cell_between_two_rows_is_not_decided_by_the_amount_column_of_a_narrow_cell()
    {
        // A price box of its own (a cell 100 px wide), shifted 0.4 pitch below its printed row. In such a narrow region the right
        // fifth is a sliver: here the true row's digits stop before it, the next row's reach it. The missing cue must not move the
        // line onto the next row; between two rows it stays Estimated.
        var rows = Uniform(10).Select(row => row with { AmountEnd = 660 }).ToList();
        rows[5] = rows[5] with { AmountEnd = 696 };
        var center = rows[4].Center + 0.4 * Pitch;
        var cell = new AiLayoutLine("1,40", new AiBoundingBox(0.7375m, (decimal)Math.Round((center - 7) / 900, 6), 0.125m, (decimal)Math.Round(14.0 / 900, 6)),
            AiBoxQuality.Estimated);
        var layout = new AiReceiptLayout([cell], false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        Assert.Equal(layout.Lines, result.Lines);
    }

    [Fact]
    public void Detected_boxes_and_boxless_lines_are_never_changed()
    {
        var rows = Uniform(8);
        var detected = new AiLayoutLine("TITOLO", new AiBoundingBox(0.15m, 0.1m, 0.4m, 0.02m));
        var boxless = new AiLayoutLine("SENZA POSIZIONE", null, AiBoxQuality.Estimated);
        var layout = new AiReceiptLayout([detected, .. Split(188, 380, Articles(8)), boxless], true);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        Assert.Same(detected, result.Lines[0]);
        Assert.Same(boxless, result.Lines[^1]);
        Assert.True(result.Incomplete);
        Assert.Equal(8, AssertRefinedOnTruth(result, OneToOne(rows, 1)));
    }

    [Fact]
    public void An_ambiguous_region_never_yields_a_refined_box_that_attests_a_neighbours_amount()
    {
        // Seven printed rows, six transcribed descriptions (one row unread, no cue tells which). The amounts are precise boxes of
        // their own on every printed row. A wrong Refined description would tighten the tolerance to 0.10 and Verify the amount
        // of the row below: the refiner must leave the descriptions Estimated, so no foreign amount is ever Verified.
        var rows = Uniform(7);
        var descriptions = Split(188, 356, Enumerable.Range(0, 6).Select(index => $"ARTICOLO {index}").ToArray())
            .Select(line => line with { Bbox = line.Bbox! with { Width = 0.4m } }).ToArray();
        var amounts = rows.Select((row, index) => new AiLayoutLine($"1,{index}0",
            new AiBoundingBox(0.74m, (decimal)((row.Center - 8) / 900), 0.11m, 16m / 900))).ToArray();
        var layout = new AiReceiptLayout([.. descriptions, .. amounts], false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        var evidence = ReceiptEvidence.Build(result)!;
        var lines = evidence.Fragments.Values.OrderBy(line => line.Order).ToArray();
        for (var description = 0; description < 6; description++)
        {
            Assert.Equal(AiBoxQuality.Estimated.ToString(), lines[description].BoxQuality);
            // Whatever row the description really is on, the amount printed on any other row is never Verified for it.
            for (var amount = 0; amount < 7; amount++)
            {
                var others = lines.Take(6).Where((_, index) => index != description).ToArray();
                var outcome = ReceiptSpatialRules.Assess(lines[6 + amount], [lines[description]], others);
                if (amount != description && amount != description + 1)
                    Assert.NotEqual(AiAmountAssociation.Verified, outcome.Association);
            }
        }
    }
}

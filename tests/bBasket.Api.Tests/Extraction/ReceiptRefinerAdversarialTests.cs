using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Imaging;
using SkiaSharp;
using Xunit;
using static bBasket.Api.Tests.Extraction.SyntheticReceipt;

namespace bBasket.Api.Tests.Extraction;

/// <summary>
/// The adversarial cases of the G1/G2 integrity review (docs/reviews/20261207-GEO-G1-G2-integrity-review.md) as regression tests,
/// on synthetic images only. Each case is built so that a cue, the declared region or the count points away from the truth: the
/// refiner must then leave the lines Estimated (or refine them on their true row), never put a Refined box on a neighbour's row,
/// and the spatial rules must never Verify a neighbour's amount.
/// </summary>
public sealed class ReceiptRefinerAdversarialTests
{
    private const double Pitch = 24;

    /// <summary>
    /// Every Refined line covers exactly its true printed rows (their centres inside its box, no other row's centre); returns how
    /// many lines are Refined. <paramref name="truth"/> maps a line to its rows; a line missing from it must not be Refined.
    /// </summary>
    private static int AssertNoRefinedOffTruth(AiReceiptLayout result, IReadOnlyList<SyntheticRow> rows, IReadOnlyDictionary<int, int[]> truth,
        int height = 900, double angle = 0)
    {
        var refined = 0;
        for (var index = 0; index < result.Lines.Count; index++)
        {
            var line = result.Lines[index];
            if (line.Quality != AiBoxQuality.Refined) continue;
            refined++;
            Assert.True(truth.TryGetValue(index, out var own), $"line {index} Refined without a known printed row");
            var (top, bottom) = VerticalOf(line.Bbox!, height);
            var covered = rows.Select((row, at) => (Center: RotatedCenter(row, height, angle), At: at))
                .Where(item => item.Center >= top && item.Center <= bottom).Select(item => item.At).ToArray();
            Assert.True(own!.SequenceEqual(covered), $"line {index} Refined on rows [{string.Join(',', covered)}], truth [{string.Join(',', own!)}]");
        }
        return refined;
    }

    private static Dictionary<int, int[]> Truth(params (int Line, int Row)[] pairs) => pairs.ToDictionary(pair => pair.Line, pair => new[] { pair.Row });

    private static Dictionary<int, int[]> Shifted(int lines, Func<int, int> rowOf)
        => Enumerable.Range(0, lines).ToDictionary(line => line, line => new[] { rowOf(line) });

    /// <summary>Every amount of <paramref name="amountRows"/> Verified for a description is the one printed on its own row.</summary>
    private static void AssertNoForeignAmountVerified(AiReceiptLayout result, int[] descriptionRows, int[] amountRows)
    {
        var evidence = ReceiptEvidence.Build(result)!;
        var lines = evidence.Fragments.Values.OrderBy(line => line.Order).ToArray();
        for (var d = 0; d < descriptionRows.Length; d++)
        {
            var others = lines.Take(descriptionRows.Length).Where((_, index) => index != d).ToArray();
            for (var a = 0; a < amountRows.Length; a++)
            {
                if (amountRows[a] == descriptionRows[d]) continue;
                var outcome = ReceiptSpatialRules.Assess(lines[descriptionRows.Length + a], [lines[d]], others);
                Assert.True(outcome.Association != AiAmountAssociation.Verified,
                    $"description on row {descriptionRows[d]} Verified with the amount printed on row {amountRows[a]}");
            }
        }
    }

    // ---- B1: the declared region is not trusted for position -----------------------------------------------------------------

    [Theory]
    [InlineData(0.55)]
    [InlineData(0.6)]
    [InlineData(1.1)]
    [InlineData(-0.6)]
    [InlineData(-1.1)]
    public void A_table_drawn_off_by_more_than_half_a_pitch_with_an_unread_row_beyond_its_edge_is_never_refined_shifted(double shift)
    {
        // Fourteen printed rows; the transcriber read rows 1..12 as twelve lines but drew their region shifted. Rows 0 and 13
        // (unread neighbours) make a shift of the whole table as cheap as the truth: nothing can be certain.
        var rows = Uniform(14);
        var top = 188 + Pitch + shift * Pitch;
        var layout = new AiReceiptLayout(Split(top, top + 12 * Pitch, Articles(12)), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        Assert.Equal(0, AssertNoRefinedOffTruth(result, rows, Shifted(12, line => line + 1)));
    }

    [Theory]
    [InlineData(0.55)]
    [InlineData(-0.6)]
    public void A_table_drawn_off_with_only_one_unread_neighbour_is_never_refined_shifted(double shift)
    {
        // Twelve rows read, one more unread printed row below (or above): the region shifted toward it.
        var below = shift > 0;
        var rows = Uniform(13, firstCenter: below ? 200 : 176);
        var top = 188 + shift * Pitch;
        var layout = new AiReceiptLayout(Split(top, top + 12 * Pitch, Articles(12)), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        Assert.Equal(0, AssertNoRefinedOffTruth(result, rows, Shifted(12, line => below ? line : line + 1)));
    }

    [Fact]
    public void A_table_whose_last_neighbour_row_has_a_precise_box_is_count_anchored()
    {
        // Same shifted region, but the row below is a Detected line of its own: it delimits the table, which is then certain.
        var rows = Uniform(13);
        var top = 188 + 0.6 * Pitch;
        var lines = Split(top, top + 12 * Pitch, Articles(12)).ToList();
        lines.Add(new AiLayoutLine("TOTALE 9,99", new AiBoundingBox(0.125m, (decimal)((rows[12].Center - 8) / 900), 0.75m, 16m / 900)));

        var result = ReceiptBoxRefiner.Refine(Render(rows), new AiReceiptLayout(lines, false));

        Assert.Equal(12, AssertNoRefinedOffTruth(result, rows, Shifted(12, line => line)));
    }

    [Theory]
    [InlineData(0.7)]
    [InlineData(-0.7)]
    [InlineData(1.2)]
    public void A_table_delimited_by_blank_paper_is_count_anchored_whatever_the_drift_of_its_region(double shift)
    {
        // Twelve rows, a blank line, then a total row; nothing above. The region of the twelve lines is drawn off: the blank paper
        // (not the region) decides where the table ends, so every line is certain and on its own row.
        var rows = Uniform(12).Append(new SyntheticRow(200 + 13 * Pitch)).ToList();
        var top = 188 + shift * Pitch;
        var layout = new AiReceiptLayout(Split(top, top + 12 * Pitch, Articles(12)), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        Assert.Equal(12, AssertNoRefinedOffTruth(result, rows, Shifted(12, line => line)));
    }

    [Fact]
    public void A_description_column_drawn_low_never_attests_the_amount_of_the_row_below()
    {
        // Eight articles and a total row; the description column is drawn 0.6 pitch low, the amounts are precise boxes.
        var rows = Uniform(9);
        var top = 188 + 0.6 * Pitch;
        var descriptions = Split(top, top + 8 * Pitch, Enumerable.Range(0, 8).Select(index => $"DESC {index}").ToArray())
            .Select(line => line with { Bbox = line.Bbox! with { Width = 0.4m } }).ToArray();
        var amounts = rows.Select((row, index) => new AiLayoutLine($"1,{index}0",
            new AiBoundingBox(0.74m, (decimal)((row.Center - 8) / 900), 0.11m, 16m / 900))).ToArray();
        var layout = new AiReceiptLayout([.. descriptions, .. amounts], false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        AssertNoRefinedOffTruth(result, rows, Shifted(8, line => line));
        AssertNoForeignAmountVerified(result, [.. Enumerable.Range(0, 8)], [.. Enumerable.Range(0, 9)]);
    }

    // ---- B2: a text cue alone never decides the count --------------------------------------------------------------------------

    [Fact]
    public void A_quantity_detail_printed_on_the_article_row_does_not_swallow_the_next_row()
    {
        // Eleven priced rows, ten lines: row 7 was not read. Line 2 holds a quantity detail printed on its OWN row: the cue says
        // two rows, the ink says otherwise (the next row has its own amount).
        var rows = Uniform(11);
        var texts = Articles(11).Where((_, index) => index != 7).ToArray();
        texts[2] = "ARTICOLO 2 6 x 0,23 1,38";
        var layout = new AiReceiptLayout(Split(188, 452, texts), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        AssertNoRefinedOffTruth(result, rows, Shifted(10, line => line < 7 ? line : line + 1));
    }

    [Fact]
    public void A_quantity_detail_read_as_its_own_line_never_takes_two_rows()
    {
        // The detail is its own printed row (no amount ink) and its own line; printed row 8 (priced) was not read.
        var rows = Uniform(12);
        rows[3] = new SyntheticRow(rows[3].Center, Start: 150, End: 330, Amount: false);
        var texts = Articles(12).Where((_, index) => index != 8).ToArray();
        texts[3] = "6 x 0,23";
        var layout = new AiReceiptLayout(Split(188, 188 + 12 * Pitch, texts), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        AssertNoRefinedOffTruth(result, rows, Shifted(11, line => line < 8 ? line : line + 1));
    }

    [Fact]
    public void A_detail_line_in_a_narrow_description_column_never_shifts_the_column_onto_foreign_amounts()
    {
        // Ten printed rows; row 3 is a quantity detail (no amount). The description column (narrow: no amount cue) reads the
        // detail as its own line and misses the description of row 6. The amounts are precise boxes.
        var rows = Uniform(10);
        rows[3] = new SyntheticRow(rows[3].Center, Start: 150, End: 330, Amount: false);
        string[] texts = ["DESC 0", "DESC 1", "DESC 2", "6 x 0,23", "DESC 4", "DESC 5", "DESC 7", "DESC 8", "DESC 9"];
        int[] truth = [0, 1, 2, 3, 4, 5, 7, 8, 9];
        var descriptions = Split(188, 188 + 10 * Pitch, texts).Select(line => line with { Bbox = line.Bbox! with { Width = 0.4m } }).ToArray();
        int[] priced = [0, 1, 2, 4, 5, 6, 7, 8, 9];
        var amounts = priced.Select(index => new AiLayoutLine($"1,{index}0",
            new AiBoundingBox(0.74m, (decimal)((rows[index].Center - 8) / 900), 0.11m, 16m / 900))).ToArray();
        var layout = new AiReceiptLayout([.. descriptions, .. amounts], false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        AssertNoRefinedOffTruth(result, rows, Shifted(9, line => truth[line]));
        AssertNoForeignAmountVerified(result, truth, priced);
    }

    [Fact]
    public void A_multipack_name_is_not_a_quantity_detail()
    {
        // «ACQUA 3X0,33L» names a product: it is no reason for its line to cover the unpriced row below (a note nobody read).
        var rows = Uniform(10);
        rows[3] = new SyntheticRow(rows[3].Center, Start: 150, End: 330, Amount: false);
        var texts = Articles(9);
        texts[2] = "ACQUA 3X0,33 1,38";
        var layout = new AiReceiptLayout(Split(188, 428, texts), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        Assert.Equal(AiBoxQuality.Estimated, result.Lines[2].Quality);
        AssertNoRefinedOffTruth(result, rows, Shifted(9, line => line < 3 ? line : line + 1));
    }

    // ---- B3: rows the detector does not see ----------------------------------------------------------------------------------

    [Fact]
    public void An_unread_row_and_an_undetected_short_row_never_balance_into_a_shift()
    {
        // Twelve printed rows: row 3 is a two-glyph row («KG») that was read, row 8 was not read. Equal counts prove nothing.
        var rows = Uniform(12);
        rows[3] = new SyntheticRow(rows[3].Center, Start: 120, End: 134, Amount: false);
        var texts = Articles(12).Where((_, index) => index != 8).ToArray();
        texts[3] = "KG";
        var layout = new AiReceiptLayout(Split(188, 188 + 12 * Pitch, texts), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        AssertNoRefinedOffTruth(result, rows, Shifted(11, line => line < 8 ? line : line + 1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_region_at_the_tile_edge_with_a_short_row_never_shifts_onto_the_edge(bool top)
    {
        // Ten rows all read, the region touches the tile edge; one short row is hard to see. Without ink on the edge nothing was
        // cut there, so no line may be pushed off the edge to make the count fit.
        const int height = 400;
        var first = top ? 14 : 170;
        var rows = Enumerable.Range(0, 10).Select(index => new SyntheticRow(first + Pitch * index, End: 460 - index % 3 * 40)).ToList();
        var shortRow = top ? 4 : 5;
        rows[shortRow] = new SyntheticRow(rows[shortRow].Center, Start: 120, End: 134, Amount: false);
        var texts = Articles(10);
        texts[shortRow] = "KG";
        var layout = new AiReceiptLayout(top ? Split(2, 242, texts, height) : Split(158, 398, texts, height), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows, height), layout);

        AssertNoRefinedOffTruth(result, rows, Shifted(10, line => line), height);
    }

    [Fact]
    public void A_row_cut_by_the_tile_top_and_read_needs_ink_on_the_edge_to_be_skipped()
    {
        // The first printed row is cut by the tile: only its lower half is on the image (ink touches the edge). The transcriber
        // read it as line 0: it has no detected row, the others are certain.
        var rows = Enumerable.Range(0, 9).Select(index => new SyntheticRow(-4 + Pitch * index, End: 460 - index % 3 * 40)).ToList();
        var layout = new AiReceiptLayout(Split(0, 216, Articles(9)), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        Assert.NotEqual(AiBoxQuality.Refined, result.Lines[0].Quality);
        Assert.True(AssertNoRefinedOffTruth(result, rows, Shifted(9, line => line)) >= 7);
    }

    [Fact]
    public void Two_lines_read_on_one_printed_row_never_push_the_rest_down()
    {
        // Ten printed rows, eleven lines: the transcriber split row 4 into two lines with boxes of their own share.
        var rows = Uniform(10);
        var texts = Articles(10).ToList();
        texts.Insert(5, "OFFERTA");
        var layout = new AiReceiptLayout(Split(188, 428, texts), false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        AssertNoRefinedOffTruth(result, rows, Shifted(11, line => line <= 4 ? line : line - 1).Where(pair => pair.Key != 5)
            .ToDictionary(pair => pair.Key, pair => pair.Value));
    }

    // ---- S1/S2/S3: tilted pages, competing groups, single-line estimates ------------------------------------------------------

    [Theory]
    [InlineData(1.0)]
    [InlineData(2.0)]
    [InlineData(2.5)]
    [InlineData(3.0)]
    [InlineData(-3.0)]
    public void Two_columns_of_a_tilted_page_never_attest_an_amount_of_another_row(double angle)
    {
        // A description column and a price column, each an exact even split around its own ink, on a page tilted by a few
        // degrees: each column alone looks clean, but across the page a row drifts by up to a pitch.
        var rows = Uniform(10, firstCenter: 340).Select(row => row with { End = 400 }).ToList();
        double Y(SyntheticRow row, double x) { var r = angle * Math.PI / 180; return 450 + (x - 400) * Math.Sin(r) + (row.Center - 450) * Math.Cos(r); }
        var (descTop, priceTop) = (Y(rows[0], 260) - 12, Y(rows[0], 640) - 12);
        var descriptions = Split(descTop, descTop + 240, Enumerable.Range(0, 10).Select(index => $"DESC {index}").ToArray())
            .Select(line => line with { Bbox = line.Bbox! with { X = 0.125m, Width = 0.4m } }).ToArray();
        var prices = Split(priceTop, priceTop + 240, Enumerable.Range(0, 10).Select(index => $"1,{index}0").ToArray())
            .Select(line => line with { Bbox = line.Bbox! with { X = 0.72m, Width = 0.16m } }).ToArray();

        var result = ReceiptBoxRefiner.Refine(Render(rows, angle: angle), new AiReceiptLayout([.. descriptions, .. prices], false));

        AssertNoForeignAmountVerified(result, [.. Enumerable.Range(0, 10)], [.. Enumerable.Range(0, 10)]);
        // Across the 800 px page a tilt of a degree or more drifts by more than a quarter pitch: nothing is Refined.
        Assert.All(result.Lines, line => Assert.Equal(AiBoxQuality.Estimated, line.Quality));
    }

    [Fact]
    public void A_nearly_straight_page_still_refines_both_columns_on_their_rows()
    {
        var rows = Uniform(10, firstCenter: 340).Select(row => row with { End = 400 }).ToList();
        var descriptions = Split(328, 568, Enumerable.Range(0, 10).Select(index => $"DESC {index}").ToArray())
            .Select(line => line with { Bbox = line.Bbox! with { X = 0.125m, Width = 0.4m } }).ToArray();
        var prices = Split(328, 568, Enumerable.Range(0, 10).Select(index => $"1,{index}0").ToArray())
            .Select(line => line with { Bbox = line.Bbox! with { X = 0.72m, Width = 0.16m } }).ToArray();

        var result = ReceiptBoxRefiner.Refine(Render(rows, angle: 0.2), new AiReceiptLayout([.. descriptions, .. prices], false));

        Assert.Equal(20, AssertNoRefinedOffTruth(result, rows, Shifted(20, line => line % 10), angle: 0.2));
        var evidence = ReceiptEvidence.Build(result)!;
        var lines = evidence.Fragments.Values.OrderBy(line => line.Order).ToArray();
        for (var row = 0; row < 10; row++)
            Assert.Equal(AiAmountAssociation.Verified, ReceiptSpatialRules.Assess(lines[10 + row], [lines[row]], lines.Take(10).Where((_, i) => i != row).ToArray()).Association);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Two_estimated_regions_claiming_the_same_printed_row_are_never_refined_on_it(bool overlapping)
    {
        // Region A (six lines, true rows 0..5) is drawn one row low; region B (four lines) is drawn right. With row 6 unread (or
        // read by B) the regions meet on one printed row: one owner at most, and no shift of A.
        var rows = Uniform(overlapping ? 10 : 11);
        var a = Split(188 + Pitch, 188 + 7 * Pitch, Articles(6));
        var bTop = overlapping ? 188 + 6 * Pitch : 188 + 7 * Pitch;
        var b = Split(bTop, bTop + 4 * Pitch, Articles(4, 6)).Select(line => line with { Bbox = line.Bbox! with { X = 0.13m } }).ToArray();

        var result = ReceiptBoxRefiner.Refine(Render(rows), new AiReceiptLayout([.. a, .. b], false));

        var truth = Shifted(6, line => line);
        foreach (var line in Enumerable.Range(6, 4)) truth[line] = [overlapping ? line : line + 1];
        AssertNoRefinedOffTruth(result, rows, truth);
    }

    [Theory]
    [InlineData(0.2)]
    [InlineData(0.4)]
    [InlineData(0.6)]
    [InlineData(0.8)]
    [InlineData(1.0)]
    public void Single_line_estimates_move_onto_a_near_row_but_stay_estimated(double offset)
    {
        // A JSON transcriber gives each line its own Estimated box; here every box is off by a fraction of a pitch, and the rows
        // are a pitch apart: a single box cannot tell its row from the next one (at 0.8 it is nearer to the next). It may move
        // onto a row it lies within 0.35 pitch of, as a better picture of its estimate, but never becomes Refined.
        var rows = Uniform(10);
        var lines = rows.Select((row, index) => new AiLayoutLine($"ARTICOLO {index} 1,{index}0",
            new AiBoundingBox(0.125m, (decimal)Math.Round((row.Center + offset * Pitch - 8) / 900, 6), 0.75m, (decimal)Math.Round(16.0 / 900, 6)),
            AiBoxQuality.Estimated)).ToArray();
        var layout = new AiReceiptLayout(lines, false);

        var result = ReceiptBoxRefiner.Refine(Render(rows), layout);

        Assert.All(result.Lines, line => Assert.Equal(AiBoxQuality.Estimated, line.Quality));
        for (var index = 0; index < rows.Count; index++)
        {
            var (line, before) = (result.Lines[index], layout.Lines[index]);
            if (line == before) continue;
            Assert.Equal(before.Bbox, line.RawBbox);
            var nearest = rows.MinBy(row => Math.Abs(row.Center - CenterOf(before.Bbox!)))!;
            Assert.True(Math.Abs(nearest.Center - CenterOf(before.Bbox!)) <= 0.35 * Pitch, $"line {index} moved from {CenterOf(before.Bbox!):0.0}");
            Assert.InRange(nearest.Center, VerticalOf(line.Bbox!).Top, VerticalOf(line.Bbox!).Bottom);
        }
        if (offset == 0.2) Assert.All(result.Lines, line => Assert.NotNull(line.RawBbox));
        if (offset is 0.4 or 0.6) Assert.Equal(layout.Lines, result.Lines);
    }

    [Fact]
    public void A_single_line_estimate_on_an_isolated_row_is_refined()
    {
        var rows = new List<SyntheticRow> { new(200), new(320), new(440) };
        var lines = rows.Select((row, index) => new AiLayoutLine($"RIGA {index} 1,{index}0",
            new AiBoundingBox(0.125m, (decimal)Math.Round((row.Center + 4 - 10) / 900, 6), 0.75m, (decimal)Math.Round(20.0 / 900, 6)),
            AiBoxQuality.Estimated)).ToArray();

        var result = ReceiptBoxRefiner.Refine(Render(rows), new AiReceiptLayout(lines, false));

        Assert.Equal(3, AssertNoRefinedOffTruth(result, rows, Shifted(3, line => line)));
    }

    // ---- S5: the detector ----------------------------------------------------------------------------------------------------

    private static GrayImage TextPage(string[] lines, float size, int doubleAt)
    {
        using var bitmap = new SKBitmap(800, 900);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            using var typeface = SKTypeface.FromFamilyName("monospace", SKFontStyle.Normal) ?? SKTypeface.Default;
            using var paint = new SKPaint { Color = new SKColor(30, 30, 30), IsAntialias = true };
            float y = 120;
            for (var index = 0; index < lines.Length; index++)
            {
                var fontSize = index == doubleAt ? size * 2 : size;
                using var font = new SKFont(typeface, fontSize);
                y += fontSize * 1.35f;
                canvas.DrawText(lines[index], 110, y, SKTextAlign.Left, font, paint);
            }
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        using var decoded = SKBitmap.Decode(data);
        return GrayImage.FromBitmap(decoded);
    }

    private static readonly string[] PrintedLines = ["LATTE INTERO PS 1L          1,29 B", "PANE COMUNE KG              2,10 A",
        "MELE GOLDEN                 3,05 A", "  0,574 kg x 1,99 EUR/kg", "RISO ARBORIO 1KG            1,80 A", "ACQUA NAT 1,5L X6           1,74 C",
        "TOTALE EURO    10,98", "CONTANTI                   20,00", "RESTO                       9,02", "YOGURT BIANCO 125G          0,59 A",
        "UOVA FRESCHE X6             1,99 A", "A", "BISCOTTI FROLLINI           2,35 B", "CAFFE MACINATO 250G         3,49 C"];

    [Theory]
    [InlineData(12f)]
    [InlineData(16f)]
    public void A_row_of_a_single_character_is_a_printed_row(float size)
    {
        var model = ReceiptRowDetector.Detect(TextPage(PrintedLines, size, doubleAt: -1));

        Assert.Equal(PrintedLines.Length, model.Rows.Count);
    }

    [Theory]
    [InlineData(12f)]
    [InlineData(16f)]
    public void A_double_height_row_is_never_two_confident_rows(float size)
    {
        var model = ReceiptRowDetector.Detect(TextPage(PrintedLines, size, doubleAt: 6));

        // Either one row, or two pieces that the refiner will never stand a box on (and no gap to cut a tile through it).
        Assert.InRange(model.Rows.Count, PrintedLines.Length, PrintedLines.Length + 1);
        if (model.Rows.Count == PrintedLines.Length + 1)
        {
            var pieces = model.Rows.Where(row => row.Confidence <= ReceiptRowDetector.UncertainConfidence).ToArray();
            Assert.Equal(2, pieces.Length);
            Assert.Equal(pieces[0].Index + 1, pieces[1].Index);
            Assert.DoesNotContain(model.Gaps, gap => gap.AboveRow == pieces[0].Index);
        }
    }

    [Fact]
    public void Rows_in_a_shadow_are_still_rows()
    {
        // The lower half of the page (from the whitespace between two rows down) lies in a shadow at 40 % of the brightness.
        var rows = Uniform(24, firstCenter: 120);
        using var bitmap = Bitmap(rows);
        using (var canvas = new SKCanvas(bitmap))
        {
            using var shade = new SKPaint { Color = new SKColor(0, 0, 0, 153), BlendMode = SKBlendMode.SrcOver };
            canvas.DrawRect(0, 444, 800, 456, shade);
        }
        var model = ReceiptRowDetector.Detect(GrayImage.FromBitmap(bitmap));

        Assert.Equal(24, model.Rows.Count);
    }
}

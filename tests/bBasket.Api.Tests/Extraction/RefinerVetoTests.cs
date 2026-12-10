using bBasket.Api.Tests.Extraction.Integrity;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using SkiaSharp;
using Xunit;
using static bBasket.Api.Tests.Extraction.Integrity.IntegrityPage;

namespace bBasket.Api.Tests.Extraction;

/// <summary>
/// GEO-INT PA (refine-v2): the fail-closed veto on the promotion to Refined and the tilt limit on Detected boxes. Synthetic pages
/// only (IntegrityPage: 800 px wide, rows at a 24 px pitch). Every veto keeps the lines, their order and their text; a vetoed
/// group keeps the transcriber's Estimated boxes; the reason reaches the diagnostics collector, never the economic path.
/// </summary>
public sealed class RefinerVetoTests
{
    private const int PageHeight = 900;

    [Fact]
    public void A_straight_clean_table_is_still_refined()
    {
        var rows = Uniform(10);
        var lines = Split(188, 188 + 10 * 24, Articles(10));
        var vetoes = new List<RefinerVeto>();
        var result = ReceiptBoxRefiner.Refine(Render(rows), new AiReceiptLayout(lines, false), vetoes);
        Assert.All(result.Lines, line => Assert.Equal(AiBoxQuality.Refined, line.Quality));
        Assert.Empty(vetoes);
    }

    [Fact]
    public void Straight_single_cell_boxes_of_a_fully_read_table_are_still_refined()
    {
        // Cloud style: every printed row read as its own Estimated box, a few pixels off, none skipped.
        var rows = Uniform(10);
        var lines = rows.Select((row, index) => Cell($"ARTICOLO {index}", row.Center + 3)).ToArray();
        var vetoes = new List<RefinerVeto>();
        var result = ReceiptBoxRefiner.Refine(Render(rows), new AiReceiptLayout(lines, false), vetoes);
        Assert.All(result.Lines, line => Assert.Equal(AiBoxQuality.Refined, line.Quality));
        Assert.Empty(vetoes);
    }

    [Fact]
    public void A_paper_edge_above_the_table_is_no_unread_row()
    {
        // The wood around the receipt (luminance ~105) above the paper: not text, never an unread row.
        var rows = Uniform(10);
        var lines = rows.Select((row, index) => Cell($"ARTICOLO {index}", row.Center)).ToArray();
        var vetoes = new List<RefinerVeto>();
        var result = ReceiptBoxRefiner.Refine(RenderOnWood(rows, 150), new AiReceiptLayout(lines, false), vetoes);
        Assert.All(result.Lines, line => Assert.Equal(AiBoxQuality.Refined, line.Quality));
        Assert.Empty(vetoes);
    }

    [Fact]
    public void A_row_cut_by_the_image_edge_and_left_unread_does_not_veto_the_run()
    {
        // A tile cut through a printed row: the half row at the top edge is not read (the neighbouring tile reads it whole).
        var rows = Uniform(10, firstCenter: 4);
        var lines = rows.Skip(1).Select((row, index) => Cell($"ARTICOLO {index}", row.Center)).ToArray();
        var vetoes = new List<RefinerVeto>();
        var result = ReceiptBoxRefiner.Refine(Render(rows), new AiReceiptLayout(lines, false), vetoes);
        Assert.All(result.Lines, line => Assert.Equal(AiBoxQuality.Refined, line.Quality));
        Assert.Empty(vetoes);
    }

    [Fact]
    public void A_full_row_left_unread_in_a_run_of_single_boxes_vetoes_the_run()
    {
        // 10 printed rows, 9 read: one printed row is unread and nothing in the boxes tells which one (a box may be one row off,
        // the R3 sequence error).
        var rows = Uniform(10);
        var lines = Enumerable.Range(0, 9).Select(index => Cell($"ARTICOLO {index}", rows[index].Center)).ToArray();
        var vetoes = new List<RefinerVeto>();
        var result = ReceiptBoxRefiner.Refine(Render(rows), new AiReceiptLayout(lines, false), vetoes);
        AssertKeptEstimated(lines, result);
        Assert.Contains(vetoes, veto => veto.Reason == RefinerVetoReasons.UnreadRow);
    }

    [Theory]
    [InlineData(1.5)]
    [InlineData(-1.5)]
    public void A_tilted_page_promotes_nothing(double angle)
    {
        var rows = Uniform(10);
        var lines = rows.Select((row, index) => Cell($"ARTICOLO {index}", row.Center)).ToArray();
        var vetoes = new List<RefinerVeto>();
        var result = ReceiptBoxRefiner.Refine(Render(rows, PageHeight, angle), new AiReceiptLayout(lines, false), vetoes);
        Assert.DoesNotContain(result.Lines, line => line.Quality == AiBoxQuality.Refined);
        Assert.Equal(lines.Select(line => line.Text), result.Lines.Select(line => line.Text));
        Assert.All(vetoes, veto => Assert.Equal(RefinerVetoReasons.Tilt, veto.Reason));
    }

    [Fact]
    public void A_group_with_an_unread_ink_row_next_to_it_is_undelimited()
    {
        // 9 printed rows, the description region covers rows 1..8 only: printed row 0 (no amount, an unread line) touches the
        // group, which could sit one row off.
        var rows = Uniform(9);
        var lines = Split(188 + 24, 188 + 9 * 24, Articles(8));
        var vetoes = new List<RefinerVeto>();
        var result = ReceiptBoxRefiner.Refine(Render(rows), new AiReceiptLayout(lines, false), vetoes);
        AssertKeptEstimated(lines, result);
        Assert.Contains(vetoes, veto => veto.Reason == RefinerVetoReasons.Undelimited && veto.FirstLine == 0 && veto.Lines == 8);
    }

    [Fact]
    public void A_neighbour_row_read_by_a_detected_box_delimits_the_group()
    {
        var rows = Uniform(9);
        var header = new AiLayoutLine("HEADER", new AiBoundingBox(0.15m, (decimal)((rows[0].Center - 8) / PageHeight), 0.4m, 16m / PageHeight));
        var lines = new[] { header }.Concat(Split(188 + 24, 188 + 9 * 24, Articles(8))).ToArray();
        var vetoes = new List<RefinerVeto>();
        var result = ReceiptBoxRefiner.Refine(Render(rows), new AiReceiptLayout(lines, false), vetoes);
        Assert.Equal(AiBoxQuality.Detected, result.Lines[0].Quality);
        Assert.All(result.Lines.Skip(1), line => Assert.Equal(AiBoxQuality.Refined, line.Quality));
        Assert.Empty(vetoes);
    }

    [Theory]
    [InlineData(2.5)]
    [InlineData(3.0)]
    [InlineData(-3.0)]
    public void A0_detected_cells_of_two_columns_on_a_tilted_page_attest_no_foreign_row(double angle)
    {
        // Native layout on a tilted page: axis-aligned Detected boxes exactly around the slanted ink of each cell. The amount
        // column drifts up to a row against the description column: spatial-v2 would verify a neighbour's amount (A0, 9 of 10).
        var rows = Uniform(10);
        var descriptions = rows.Select((row, index) => new AiLayoutLine($"DESC {index}", Enclosing(row.Center, 120, row.End, row.Height, angle))).ToArray();
        var amounts = rows.Select((row, index) => new AiLayoutLine($"1,{index}0", Enclosing(row.Center, 600, row.AmountEnd, row.Height, angle))).ToArray();
        var vetoes = new List<RefinerVeto>();
        var result = ReceiptBoxRefiner.Refine(Render(rows, PageHeight, angle), new AiReceiptLayout([.. descriptions, .. amounts], false), vetoes);
        Assert.All(result.Lines, line => Assert.Equal(AiBoxQuality.Estimated, line.Quality));
        Assert.Contains(vetoes, veto => veto.Reason == RefinerVetoReasons.TiltDetected);
        Assert.Equal(0, ForeignVerified(result, rows.Count));
    }

    [Fact]
    public void Detected_cells_of_a_straight_page_stay_detected_and_verified_on_their_own_row()
    {
        var rows = Uniform(10);
        var descriptions = rows.Select((row, index) => new AiLayoutLine($"DESC {index}", Enclosing(row.Center, 120, row.End, row.Height, 0))).ToArray();
        var amounts = rows.Select((row, index) => new AiLayoutLine($"1,{index}0", Enclosing(row.Center, 600, row.AmountEnd, row.Height, 0))).ToArray();
        var result = ReceiptBoxRefiner.Refine(Render(rows), new AiReceiptLayout([.. descriptions, .. amounts], false));
        Assert.All(result.Lines, line => Assert.Equal(AiBoxQuality.Detected, line.Quality));
        Assert.Equal(0, ForeignVerified(result, rows.Count));
    }

    [Fact]
    public void The_refiner_version_is_pinned()
        => Assert.Equal("refine-v2", ReceiptBoxRefiner.Version);

    private static AiLayoutLine Cell(string text, double center)
        => new(text, new AiBoundingBox(0.15m, (decimal)((center - 9) / PageHeight), 0.45m, 18m / PageHeight), AiBoxQuality.Estimated);

    private static void AssertKeptEstimated(AiLayoutLine[] lines, AiReceiptLayout result)
    {
        Assert.Equal(lines.Length, result.Lines.Count);
        for (var index = 0; index < lines.Length; index++)
        {
            Assert.Equal(lines[index].Text, result.Lines[index].Text);
            Assert.NotEqual(AiBoxQuality.Refined, result.Lines[index].Quality);
        }
    }

    /// <summary>The axis-aligned box around the ink of a cell [left, right] of the row at <paramref name="center"/>, rotated like Render.</summary>
    private static AiBoundingBox Enclosing(double center, double left, double right, int height, double angle)
    {
        var (sin, cos) = Math.SinCos(angle * Math.PI / 180);
        var corners = new[] { (left, center - height / 2.0), (right, center - height / 2.0), (left, center + height / 2.0), (right, center + height / 2.0) }
            .Select(point => (X: Width / 2.0 + (point.Item1 - Width / 2.0) * cos - (point.Item2 - PageHeight / 2.0) * sin,
                Y: PageHeight / 2.0 + (point.Item1 - Width / 2.0) * sin + (point.Item2 - PageHeight / 2.0) * cos)).ToArray();
        var (x0, x1, y0, y1) = (corners.Min(p => p.X), corners.Max(p => p.X), corners.Min(p => p.Y), corners.Max(p => p.Y));
        return new AiBoundingBox(Round(x0 / Width), Round(y0 / PageHeight), Round((x1 - x0) / Width), Round((y1 - y0) / PageHeight));

        static decimal Round(double value) => Math.Round((decimal)value, 6);
    }

    /// <summary>Amount lines (after <paramref name="count"/> descriptions) Verified with the description of another row.</summary>
    private static int ForeignVerified(AiReceiptLayout result, int count)
    {
        var lines = ReceiptEvidence.Build(result)!.Fragments.Values.OrderBy(line => line.Order).ToArray();
        var wrong = 0;
        for (var d = 0; d < count; d++)
        {
            var others = lines.Take(count).Where((_, i) => i != d).ToArray();
            for (var a = 0; a < count; a++)
                if (a != d && ReceiptSpatialRules.Assess(lines[count + a], [lines[d]], others).Association == AiAmountAssociation.Verified) wrong++;
        }
        return wrong;
    }

    /// <summary>As <see cref="IntegrityPage.Render"/>, with the wood around the receipt above <paramref name="paperTop"/>.</summary>
    private static byte[] RenderOnWood(IReadOnlyList<IntegrityRow> rows, int paperTop)
    {
        using var source = SKBitmap.Decode(IntegrityPage.Render(rows));
        using (var canvas = new SKCanvas(source))
        using (var wood = new SKPaint { Color = new SKColor(120, 100, 80) })
            canvas.DrawRect(0, 0, Width, paperTop, wood);
        using var data = source.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }
}

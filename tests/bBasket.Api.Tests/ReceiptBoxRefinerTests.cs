using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using SkiaSharp;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// X2-C2: deterministic refinement of Estimated boxes against bands of printed ink. Images are synthetic (strokes that mimic
/// printed lines of uneven height on white paper); no receipt photo is involved.
/// </summary>
public sealed class ReceiptBoxRefinerTests
{
    private const int Width = 1000;
    private const int Height = 1400;

    /// <summary>One printed line: left/right ink extent and vertical extent in pixels.</summary>
    private sealed record Row(int Left, int Right, int Top, int Bottom);

    private static byte[] Image(IReadOnlyList<Row> rows, int width = Width, int height = Height)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = false };
            foreach (var row in rows)
            {
                // Strokes of 3 px every 7 px (about 40% coverage), small height variation and a gap every sixth stroke: text-like.
                var index = 0;
                for (var x = row.Left; x + 3 <= row.Right; x += 7, index++)
                {
                    if (index % 6 == 5) { x += 8; continue; }
                    var shortening = index % 4;
                    canvas.DrawRect(x, row.Top + shortening, 3, row.Bottom - row.Top - shortening, ink);
                }
            }
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    /// <summary>Six printed lines of uneven height, pitch about 40 px, starting at y = 300; the even share of a region (300..540).</summary>
    private static List<Row> SixRows(int left = 150, int right = 800)
    {
        int[] heights = [18, 26, 22, 30, 20, 24];
        int[] drift = [-6, 5, -4, 7, -5, 3];
        return heights.Select((h, i) =>
        {
            var center = 300 + 40 * i + 20 + drift[i];
            return new Row(left, right - i * 30, center - h / 2, center + h / 2);
        }).ToList();
    }

    private static AiLayoutLine[] Share(double regionTop, double pitch, int count, double left = 150, double right = 800,
        AiBoxQuality quality = AiBoxQuality.Estimated)
        => Enumerable.Range(0, count).Select(i => new AiLayoutLine($"riga {i}",
            new AiBoundingBox((decimal)(left / Width), (decimal)((regionTop + pitch * i) / Height), (decimal)((right - left) / Width), (decimal)(pitch / Height)),
            quality, AiLayoutRole.TableRow)).ToArray();

    private static double Iou(AiBoundingBox box, Row truth)
    {
        double x0 = (double)box.X * Width, x1 = x0 + (double)box.Width * Width, y0 = (double)box.Y * Height, y1 = y0 + (double)box.Height * Height;
        var ix = Math.Max(0, Math.Min(x1, truth.Right + 1) - Math.Max(x0, truth.Left));
        var iy = Math.Max(0, Math.Min(y1, truth.Bottom + 1) - Math.Max(y0, truth.Top));
        var inter = ix * iy;
        return inter / ((x1 - x0) * (y1 - y0) + (truth.Right + 1 - truth.Left) * (truth.Bottom + 1 - truth.Top) - inter);
    }

    private static void AssertSameShape(AiReceiptLayout before, AiReceiptLayout after)
    {
        Assert.Equal(before.Lines.Count, after.Lines.Count);
        Assert.Equal(before.Incomplete, after.Incomplete);
        for (var i = 0; i < before.Lines.Count; i++)
        {
            Assert.Equal(before.Lines[i].Text, after.Lines[i].Text);
            Assert.Equal(before.Lines[i].Role, after.Lines[i].Role);
            Assert.Equal(before.Lines[i].Cells, after.Lines[i].Cells);
        }
    }

    private static void AssertUnchanged(AiReceiptLayout before, AiReceiptLayout after)
    {
        AssertSameShape(before, after);
        Assert.Equal(before.Lines, after.Lines);
    }

    [Fact]
    public void A_coherent_region_is_refined_onto_its_ink_bands_with_high_overlap()
    {
        var rows = SixRows();
        var layout = new AiReceiptLayout(Share(300, 40, 6), false);

        var refined = ReceiptBoxRefiner.Refine(Image(rows), layout);

        AssertSameShape(layout, refined);
        Assert.All(refined.Lines, line => Assert.Equal(AiBoxQuality.Refined, line.Quality));
        for (var i = 0; i < rows.Count; i++)
        {
            Assert.True(Iou(refined.Lines[i].Bbox!, rows[i]) >= 0.75, $"line {i} IoU {Iou(refined.Lines[i].Bbox!, rows[i]):0.00}");
            // The estimate (even share of the region) is much worse than the refinement on lines of uneven height.
            Assert.True(Iou(refined.Lines[i].Bbox!, rows[i]) > Iou(layout.Lines[i].Bbox!, rows[i]));
        }
    }

    [Fact]
    public void The_horizontal_extent_comes_from_the_ink_inside_the_region()
    {
        // Ink only in the middle of a much wider declared region, plus ink outside the region that must be ignored.
        var rows = SixRows(left: 300, right: 600);
        rows.Add(new Row(20, 120, 320, 340));
        var layout = new AiReceiptLayout(Share(300, 40, 6, left: 150, right: 800), false);

        var refined = ReceiptBoxRefiner.Refine(Image(rows), layout);

        Assert.All(refined.Lines, line => Assert.Equal(AiBoxQuality.Refined, line.Quality));
        Assert.All(refined.Lines, line => Assert.InRange((double)line.Bbox!.X * Width, 290, 310));
        Assert.All(refined.Lines, line => Assert.True((double)line.Bbox!.Width * Width < 360));
    }

    [Theory]
    [InlineData(0.08)]
    [InlineData(-0.08)]
    public void A_region_declared_shifted_by_eight_percent_of_the_height_is_left_estimated(double shift)
    {
        var layout = new AiReceiptLayout(Share(300 + shift * Height, 40, 6), false);

        var result = ReceiptBoxRefiner.Refine(Image(SixRows()), layout);

        AssertUnchanged(layout, result);
        Assert.All(result.Lines, line => Assert.Equal(AiBoxQuality.Estimated, line.Quality));
    }

    [Fact]
    public void Fewer_lines_than_bands_in_the_region_is_not_refined()
    {
        // The model analysed 5 lines of a region that physically holds 6.
        var layout = new AiReceiptLayout(Share(300, 48, 5), false);
        AssertUnchanged(layout, ReceiptBoxRefiner.Refine(Image(SixRows()), layout));
    }

    [Fact]
    public void More_lines_than_bands_in_the_region_is_not_refined()
    {
        var layout = new AiReceiptLayout(Share(300, 240.0 / 7, 7), false);
        AssertUnchanged(layout, ReceiptBoxRefiner.Refine(Image(SixRows()), layout));
    }

    [Theory]
    [InlineData(0.2, true)]
    [InlineData(0.7, false)]
    public void A_line_may_move_by_at_most_half_a_pitch(double shiftInPitches, bool refined)
    {
        // Same six bands, region moved by a fraction of the 40 px pitch: coherent below half a pitch, rejected above it.
        var layout = new AiReceiptLayout(Share(300 - shiftInPitches * 40, 40, 6), false);
        var result = ReceiptBoxRefiner.Refine(Image(SixRows()), layout);
        if (refined) Assert.All(result.Lines, line => Assert.Equal(AiBoxQuality.Refined, line.Quality));
        else AssertUnchanged(layout, result);
    }

    [Fact]
    public void Fused_bands_on_crumpled_paper_snap_only_the_regular_rows_above_and_stay_estimated()
    {
        // Rows 3 and 4 touch (no paper between them): fewer bands than lines. The regular rows above the fused band snap onto
        // their ink; the rows from the fused band down share the rest of the region. Nothing becomes Refined.
        var rows = SixRows();
        rows[2] = rows[2] with { Top = 358, Bottom = 400 };
        rows[3] = rows[3] with { Top = 401, Bottom = 440 };
        var layout = new AiReceiptLayout(Share(300, 40, 6), false);

        var result = ReceiptBoxRefiner.Refine(Image(rows), layout);

        AssertSameShape(layout, result);
        Assert.All(result.Lines, line => Assert.Equal(AiBoxQuality.Estimated, line.Quality));
        // Row 2 as drawn (358..400) also overlaps row 1 (352..378): rows 1..3 make one fused band, so only row 0 is regular.
        Assert.True(Iou(result.Lines[0].Bbox!, rows[0]) >= 0.75);
        var restTop = (double)(result.Lines[0].Bbox!.Y + result.Lines[0].Bbox!.Height) * Height;
        // The snapped box carries a small padding below its band; the shared rest starts right under the band.
        Assert.All(result.Lines.Skip(1), line => Assert.True((double)line.Bbox!.Y * Height >= restTop - 4));
        Assert.All(result.Lines.Skip(1), line => Assert.Equal(result.Lines[1].Bbox!.Height, line.Bbox!.Height));
        Assert.Equal(540, (double)(result.Lines[5].Bbox!.Y + result.Lines[5].Bbox!.Height) * Height, 1);
    }

    [Fact]
    public void Pieces_of_one_printed_row_with_the_same_box_snap_together_onto_that_row()
    {
        // Seven transcribed lines, six printed rows: the first two lines are pieces of row 0 and share its share of the region.
        var rows = SixRows();
        var shares = Share(300, 40, 6);
        var layout = new AiReceiptLayout([shares[0] with { Text = "x" }, shares[0] with { Text = "6 0,24" }, .. shares.Skip(1)], false);

        var refined = ReceiptBoxRefiner.Refine(Image(rows), layout);

        AssertSameShape(layout, refined);
        Assert.All(refined.Lines, line => Assert.Equal(AiBoxQuality.Refined, line.Quality));
        Assert.Equal(refined.Lines[0].Bbox, refined.Lines[1].Bbox);
        Assert.True(Iou(refined.Lines[1].Bbox!, rows[0]) >= 0.75);
        for (var i = 1; i < rows.Count; i++) Assert.True(Iou(refined.Lines[i + 1].Bbox!, rows[i]) >= 0.75, $"row {i}");
    }
    [Fact]
    public void Detected_boxes_and_lines_without_a_box_are_never_touched_and_groups_are_independent()
    {
        var rows = SixRows();
        var detected = new AiLayoutLine("titolo", new AiBoundingBox(0.15m, 0.1m, 0.4m, 0.02m));
        var unknown = new AiLayoutLine("senza posizione", null, AiBoxQuality.Estimated);
        var good = Share(300, 40, 6);
        // A second estimated group far from any ink: it stays Estimated while the first is refined.
        var lost = Share(1000, 40, 3);
        var layout = new AiReceiptLayout([detected, .. good, unknown, .. lost], true);

        var result = ReceiptBoxRefiner.Refine(Image(rows), layout);

        AssertSameShape(layout, result);
        Assert.Equal(layout.Lines[0], result.Lines[0]);
        Assert.Equal(layout.Lines[7], result.Lines[7]);
        Assert.All(result.Lines.Skip(1).Take(6), line => Assert.Equal(AiBoxQuality.Refined, line.Quality));
        Assert.All(result.Lines.Skip(8), line => Assert.Equal(AiBoxQuality.Estimated, line.Quality));
        Assert.Equal(layout.Lines.Skip(8), result.Lines.Skip(8));
    }

    [Fact]
    public void A_moved_box_keeps_the_transcriber_box_as_raw_box_and_untouched_lines_keep_none()
    {
        // ADR-36: refined (and partially snapped) lines keep the model's box as RawBbox; lines the refiner leaves alone keep null.
        var detected = new AiLayoutLine("titolo", new AiBoundingBox(0.15m, 0.1m, 0.4m, 0.02m));
        var good = Share(300, 40, 6);
        var layout = new AiReceiptLayout([detected, .. good], false);

        var result = ReceiptBoxRefiner.Refine(Image(SixRows()), layout);

        Assert.Null(result.Lines[0].RawBbox);
        for (var i = 1; i < layout.Lines.Count; i++)
        {
            Assert.Equal(AiBoxQuality.Refined, result.Lines[i].Quality);
            Assert.Equal(layout.Lines[i].Bbox, result.Lines[i].RawBbox);
            Assert.NotEqual(result.Lines[i].Bbox, result.Lines[i].RawBbox);
        }

        var rows = SixRows();
        rows[2] = rows[2] with { Top = 358, Bottom = 400 };
        rows[3] = rows[3] with { Top = 401, Bottom = 440 };
        var partial = ReceiptBoxRefiner.Refine(Image(rows), new AiReceiptLayout(good, false));
        Assert.All(partial.Lines, line => Assert.Equal(AiBoxQuality.Estimated, line.Quality));
        Assert.Equal(good[0].Bbox, partial.Lines[0].RawBbox);
    }

    [Fact]
    public void Nothing_to_refine_or_an_undecodable_image_returns_the_layout_unchanged()
    {
        var onlyDetected = new AiReceiptLayout([new AiLayoutLine("a", new AiBoundingBox(0.1m, 0.1m, 0.2m, 0.02m)), new AiLayoutLine("b", null)], false);
        Assert.Same(onlyDetected, ReceiptBoxRefiner.Refine([1, 2, 3], onlyDetected));
        var estimated = new AiReceiptLayout(Share(300, 40, 6), false);
        Assert.Same(estimated, ReceiptBoxRefiner.Refine([1, 2, 3], estimated));
        Assert.Same(estimated, ReceiptBoxRefiner.Refine([], estimated));
    }

    [Fact]
    public void Images_above_the_decode_limit_are_downscaled_and_boxes_stay_normalized()
    {
        // 3200 x 2800 (above 2400 px): the same relative layout must refine to the same normalized boxes.
        const int big = 3200, bigHeight = 2800;
        var rows = SixRows().Select(row => new Row(row.Left * 2, row.Right * 2, row.Top * 2, row.Bottom * 2)).ToList();
        var layout = new AiReceiptLayout(Share(300, 40, 6), false);

        var refined = ReceiptBoxRefiner.Refine(Image(rows, big, bigHeight), layout with
        {
            Lines = layout.Lines.Select(line => line with { Bbox = new AiBoundingBox(line.Bbox!.X * Width / big * 2, line.Bbox.Y * Height / bigHeight * 2,
                line.Bbox.Width * Width / big * 2, line.Bbox.Height * Height / bigHeight * 2) }).ToList()
        });

        Assert.All(refined.Lines, line => Assert.Equal(AiBoxQuality.Refined, line.Quality));
        Assert.All(refined.Lines, line => Assert.True(line.Bbox is { X: >= 0, Y: >= 0 } b && b.X + b.Width <= 1 && b.Y + b.Height <= 1));
        var original = SixRows();
        for (var i = 0; i < 6; i++)
        {
            var box = refined.Lines[i].Bbox!;
            var scaled = new Row((int)((double)box.X * big / 2), (int)(((double)box.X + (double)box.Width) * big / 2),
                (int)((double)box.Y * bigHeight / 2), (int)(((double)box.Y + (double)box.Height) * bigHeight / 2));
            Assert.InRange(((scaled.Top + scaled.Bottom) / 2.0) - (original[i].Top + original[i].Bottom) / 2.0, -4, 4);
        }
    }
}

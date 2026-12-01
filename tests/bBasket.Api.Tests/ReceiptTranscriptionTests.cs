using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using SkiaSharp;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>Tiled transcription of a tall segment: reading, box mapping and the deterministic merge. All data is synthetic.</summary>
public sealed class ReceiptTranscriptionTests
{
    // A 1080x1920 segment: two tiles of 1008 px overlapping by 96 px (rows 912..1008), the cut at the middle, y = 960.
    private static readonly TranscriptionBand Upper = new(0, 1008);
    private static readonly TranscriptionBand Lower = new(912, 1008);
    private const int SegmentHeight = 1920;

    /// <summary>A printed row whose box center is at <paramref name="centerPx"/> (segment pixels), expressed in the tile's coordinates.</summary>
    private static AiLayoutLine At(string text, decimal centerPx, TranscriptionBand tile, decimal heightPx = 24)
        => new(text, new AiBoundingBox(.1m, (centerPx - heightPx / 2 - tile.Top) / tile.Height, .5m, heightPx / tile.Height));

    private static AiReceiptLayout Layout(bool incomplete = false, params AiLayoutLine[] lines) => new(lines, incomplete);

    private static AiReceiptLayout Merge(AiReceiptLayout upper, AiReceiptLayout lower)
        => ReceiptTranscription.Merge([new TileLayout(Upper, upper), new TileLayout(Lower, lower)], SegmentHeight);

    private static decimal CenterPx(AiLayoutLine line) => (line.Bbox!.Y + line.Bbox.Height / 2) * SegmentHeight;

    [Fact]
    public void Each_overlap_row_comes_from_the_tile_on_its_side_of_the_cut_and_boxes_move_to_segment_coordinates()
    {
        var merged = Merge(
            Layout(lines: [At("ALFA", 100, Upper), At("BETA", 940, Upper), At("GAMMA", 980, Upper)]),
            Layout(lines: [At("BETA", 940, Lower), At("GAMMA", 980, Lower), At("DELTA", 1500, Lower)]));
        Assert.Equal(["ALFA", "BETA", "GAMMA", "DELTA"], merged.Lines.Select(line => line.Text));
        Assert.False(merged.Incomplete);
        Assert.Equal([100m, 940m, 980m, 1500m], merged.Lines.Select(line => Math.Round(CenterPx(line))));
        Assert.All(merged.Lines, line => Assert.Equal(24m / SegmentHeight, line.Bbox!.Height, 5));
        Assert.All(merged.Lines, line => Assert.Equal((.1m, .5m), (line.Bbox!.X, line.Bbox.Width)));
    }

    [Fact]
    public void A_row_read_by_both_tiles_across_the_cut_is_one_row()
    {
        // The two reads of the same printed row fall on either side of the cut, a few pixels apart.
        var merged = Merge(
            Layout(lines: [At("ALFA", 100, Upper), At("EPSILON  1,00", 956, Upper)]),
            Layout(lines: [At("epsilon 1,00", 964, Lower), At("DELTA", 1500, Lower)]));
        Assert.Equal(["ALFA", "EPSILON  1,00", "DELTA"], merged.Lines.Select(line => line.Text));
    }

    [Fact]
    public void A_row_the_cut_would_drop_from_both_tiles_is_kept_once()
    {
        var merged = Merge(
            Layout(lines: [At("ZETA 2,00", 962, Upper)]),
            Layout(lines: [At("ZETA 2,00", 958, Lower), At("DELTA", 1500, Lower)]));
        Assert.Equal(["ZETA 2,00", "DELTA"], merged.Lines.Select(line => line.Text));
    }

    [Fact]
    public void Two_identical_consecutive_rows_near_the_cut_stay_two_rows()
    {
        // Both tiles read both rows (940 and 970): each row is read twice, by the tile that keeps it and by the other,
        // and the two printed rows are a full row apart, so nothing is merged.
        var merged = Merge(
            Layout(lines: [At("SAME 1,49", 940, Upper), At("SAME 1,49", 970, Upper)]),
            Layout(lines: [At("SAME 1,49", 940, Lower), At("SAME 1,49", 970, Lower)]));
        Assert.Equal(["SAME 1,49", "SAME 1,49"], merged.Lines.Select(line => line.Text));
        Assert.Equal([940m, 970m], merged.Lines.Select(line => Math.Round(CenterPx(line))));

        // The tile on each side reads only the row on its side.
        var split = Merge(Layout(lines: [At("SAME 1,49", 940, Upper)]), Layout(lines: [At("SAME 1,49", 970, Lower)]));
        Assert.Equal(2, split.Lines.Count);
    }

    [Fact]
    public void Identical_rows_far_from_the_cut_are_never_merged()
    {
        var merged = Merge(
            Layout(lines: [At("SAME 1,49", 300, Upper), At("SAME 1,49", 324, Upper), At("SAME 1,49", 348, Upper)]),
            Layout(lines: [At("SAME 1,49", 1500, Lower), At("SAME 1,49", 1524, Lower)]));
        Assert.Equal(5, merged.Lines.Count);
    }

    [Fact]
    public void A_row_without_a_box_is_kept_and_the_layout_is_incomplete_only_when_it_may_lie_in_an_overlap()
    {
        var unboxed = new AiLayoutLine("NO BOX", null);
        var inOverlap = Merge(Layout(lines: [At("ALFA", 940, Upper), unboxed]), Layout(lines: [At("DELTA", 1500, Lower)]));
        Assert.Equal(["ALFA", "NO BOX", "DELTA"], inOverlap.Lines.Select(line => line.Text));
        Assert.True(inOverlap.Incomplete);

        var away = Merge(Layout(lines: [At("ALFA", 100, Upper), unboxed]), Layout(lines: [At("DELTA", 1500, Lower)]));
        Assert.Equal(["ALFA", "NO BOX", "DELTA"], away.Lines.Select(line => line.Text));
        Assert.False(away.Incomplete);

        // Nothing tells where it is: it may be in the overlap.
        Assert.True(Merge(Layout(lines: [unboxed]), Layout(lines: [At("DELTA", 1500, Lower)])).Incomplete);
        // A tile that was incomplete makes the merge incomplete.
        Assert.True(Merge(Layout(true, At("ALFA", 100, Upper)), Layout(lines: [At("DELTA", 1500, Lower)])).Incomplete);
    }

    private static AiLayoutLine Row(decimal centerPx, TranscriptionBand tile, params string[] cells)
        => At(string.Join(' ', cells.Where(cell => cell.Length > 0)), centerPx, tile) with { Role = AiLayoutRole.TableRow, Cells = cells };

    [Fact]
    public void A_price_the_owning_tile_missed_at_the_cut_is_taken_from_the_other_read_of_the_same_row()
    {
        // The row lies below the cut (the lower tile owns it) but the lower tile, at its top edge, left the price cell empty.
        var merged = Merge(
            Layout(lines: [Row(100, Upper, "ALFA", "1,00"), Row(968, Upper, "ARTICOLO", "2,49")]),
            Layout(lines: [Row(972, Lower, "ARTICOLO", ""), Row(1500, Lower, "DELTA", "3,00")]));
        Assert.Equal(["ALFA 1,00", "ARTICOLO 2,49", "DELTA 3,00"], merged.Lines.Select(line => line.Text));
        Assert.Equal(["ARTICOLO", "2,49"], merged.Lines[1].Cells);

        // The same with plain text rows: the words of one read are a strict subsequence of the other's.
        var text = Merge(Layout(lines: [At("ETA 2,50", 966, Upper)]), Layout(lines: [At("ETA", 969, Lower), At("DELTA", 1500, Lower)]));
        Assert.Equal(["ETA 2,50", "DELTA"], text.Lines.Select(line => line.Text));
    }

    [Fact]
    public void Reads_that_disagree_or_belong_to_different_rows_are_never_fused()
    {
        // Different amounts for the same place: nothing is fused, the cut decides (the lower tile owns y = 970).
        var conflict = Merge(Layout(lines: [Row(968, Upper, "ARTICOLO", "2,49")]), Layout(lines: [Row(970, Lower, "ARTICOLO", "2,94")]));
        Assert.Equal(["ARTICOLO 2,94"], conflict.Lines.Select(line => line.Text));

        // Two printed rows a full row apart, one read without its price: two rows, the missing price is not borrowed.
        var distinct = Merge(Layout(lines: [Row(940, Upper, "ARTICOLO", "2,49")]), Layout(lines: [Row(972, Lower, "ARTICOLO", "")]));
        Assert.Equal(["ARTICOLO 2,49", "ARTICOLO"], distinct.Lines.Select(line => line.Text));
        Assert.Equal(["ARTICOLO", ""], distinct.Lines[1].Cells);

        // A table row and a text row at the same place are different evidence.
        var roles = Merge(Layout(lines: [Row(968, Upper, "ARTICOLO", "2,49")]), Layout(lines: [At("ARTICOLO", 970, Lower)]));
        Assert.Equal(["ARTICOLO"], roles.Lines.Select(line => line.Text));
    }

    [Fact]
    public void Merge_keeps_roles_cells_and_box_quality_of_each_row()
    {
        var row = At("ARTICOLO 1,49", 100, Upper) with
        {
            Role = AiLayoutRole.TableRow, Cells = ["ARTICOLO", "1,49"], Quality = AiBoxQuality.Estimated
        };
        var merged = Merge(Layout(lines: [row]), Layout(lines: [At("DELTA", 1500, Lower) with { Quality = AiBoxQuality.Refined }]));
        Assert.Equal((AiLayoutRole.TableRow, AiBoxQuality.Estimated), (merged.Lines[0].Role, merged.Lines[0].Quality));
        Assert.Equal(["ARTICOLO", "1,49"], merged.Lines[0].Cells);
        Assert.Equal(AiBoxQuality.Refined, merged.Lines[1].Quality);
    }

    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return encoded.ToArray();
    }

    private sealed class Reader(Func<int, AiResult<AiReceiptLayout>> answer)
    {
        public List<(int Width, int Height, string Mime)> Calls { get; } = [];

        public Task<AiResult<AiReceiptLayout>> ReadAsync(AiImage image, CancellationToken ct)
        {
            using var bitmap = SKBitmap.Decode(image.Bytes.ToArray());
            Calls.Add((bitmap.Width, bitmap.Height, image.MimeType));
            return Task.FromResult(answer(Calls.Count - 1));
        }
    }

    [Fact]
    public async Task A_tall_segment_is_read_tile_by_tile_and_the_layouts_are_merged()
    {
        var reader = new Reader(call => AiResult<AiReceiptLayout>.Success(call == 0
            ? Layout(lines: [At("ALFA", 100, Upper), At("BETA", 940, Upper)])
            : Layout(lines: [At("BETA", 940, Lower), At("GAMMA", 1500, Lower)])));
        var result = await ReceiptTranscription.ReadAsync(new AiImage(Jpeg(1080, 1920), "image/jpeg"), new ReceiptTranscriptionOptions(),
            reader.ReadAsync, default);
        Assert.Equal([(1080, 1008, "image/jpeg"), (1080, 1008, "image/jpeg")], reader.Calls);
        Assert.Equal(["ALFA", "BETA", "GAMMA"], result.Value!.Lines.Select(line => line.Text));
    }

    [Fact]
    public async Task A_segment_not_taller_than_the_aspect_is_read_with_one_call_on_the_original_image()
    {
        var image = new AiImage(Jpeg(1536, 2048), "image/jpeg");
        var layout = Layout(lines: [new AiLayoutLine("ALFA", new AiBoundingBox(.1m, .2m, .3m, .01m)), new AiLayoutLine("BETA", null)]);
        var seen = new List<AiImage>();
        var result = await ReceiptTranscription.ReadAsync(image, new ReceiptTranscriptionOptions(), (tile, _) =>
        {
            seen.Add(tile);
            return Task.FromResult(AiResult<AiReceiptLayout>.Success(layout));
        }, default);
        Assert.Same(image, Assert.Single(seen));
        Assert.Equal(layout.Lines, result.Value!.Lines);
        Assert.Equal(layout.Incomplete, result.Value.Incomplete);
    }

    [Fact]
    public async Task A_failing_tile_fails_the_segment_with_its_own_failure_and_stops_reading()
    {
        var failure = new AiFailure(AiFailureCode.Unavailable, Transient: true);
        var reader = new Reader(call => call == 0 ? AiResult<AiReceiptLayout>.Success(Layout(lines: [At("ALFA", 100, Upper)]))
            : AiResult<AiReceiptLayout>.Fail(failure));
        var result = await ReceiptTranscription.ReadAsync(new AiImage(Jpeg(1080, 1920), "image/jpeg"), new ReceiptTranscriptionOptions(),
            reader.ReadAsync, default);
        Assert.Null(result.Value);
        Assert.Equal(failure, result.Failure);
        Assert.Equal(2, reader.Calls.Count);

        var first = new Reader(_ => AiResult<AiReceiptLayout>.Fail(new AiFailure(AiFailureCode.MalformedOutput)));
        var malformed = await ReceiptTranscription.ReadAsync(new AiImage(Jpeg(1080, 1920), "image/jpeg"), new ReceiptTranscriptionOptions(),
            first.ReadAsync, default);
        Assert.Equal(AiFailureCode.MalformedOutput, malformed.Failure!.Code);
        Assert.Single(first.Calls);
    }

    [Fact]
    public async Task The_tile_count_follows_the_configured_aspect()
    {
        var reader = new Reader(_ => AiResult<AiReceiptLayout>.Success(Layout(lines: [At("ALFA", 100, Upper)])));
        await ReceiptTranscription.ReadAsync(new AiImage(Jpeg(1080, 1920), "image/jpeg"), new ReceiptTranscriptionOptions(1.8m),
            reader.ReadAsync, default);
        Assert.Single(reader.Calls);
        Assert.Equal((1080, 1920), (reader.Calls[0].Width, reader.Calls[0].Height));
    }

    [Fact]
    public async Task An_unreadable_image_is_sent_whole_instead_of_failing_the_plan()
    {
        var seen = 0;
        var result = await ReceiptTranscription.ReadAsync(new AiImage(new byte[] { 1, 2, 3 }, "image/jpeg"), new ReceiptTranscriptionOptions(),
            (_, _) =>
            {
                seen++;
                return Task.FromResult(AiResult<AiReceiptLayout>.Success(Layout(lines: [At("ALFA", 100, Upper)])));
            }, default);
        Assert.Equal(1, seen);
        Assert.NotNull(result.Value);
    }
}

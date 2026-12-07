using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Imaging;
using SkiaSharp;
using Xunit;
using static bBasket.Api.Tests.Extraction.SyntheticReceipt;

namespace bBasket.Api.Tests.Extraction;

/// <summary>
/// GEO G2 (tiling tiles-v2): tiles cut in the whitespace between printed rows, and the overlap merged by sequence. Synthetic
/// images and layouts only.
/// </summary>
public sealed class ReceiptTileCutTests
{
    // ---- cut placement -------------------------------------------------------------------------------------------------------

    // An 800 x 1800 segment: planned tiles 0..948 and 852..1800 (overlap 96 px), both planned edges through the middle of a row.
    private const int SegmentHeight = 1800;
    private static readonly ReceiptTranscriptionOptions Options = new();
    private static List<SyntheticRow> Rows() => Uniform(70, firstCenter: 60, pitch: 24);

    private static (IReadOnlyList<TranscriptionBand> Bands, AiTilingTrace Trace) Place(IReadOnlyList<SyntheticRow> rows, double angle = 0)
    {
        using var data = SKData.CreateCopy(Render(rows, SegmentHeight, angle));
        using var bitmap = SKBitmap.Decode(data);
        return ReceiptTileCuts.Place(GrayImage.FromBitmap(bitmap), Options.Plan(Width, SegmentHeight), Options);
    }

    /// <summary>True when the horizontal line at <paramref name="y"/> crosses the ink of a row.</summary>
    private static bool Crosses(IEnumerable<SyntheticRow> rows, double y)
        => rows.Any(row => y > row.Center - row.Height / 2.0 && y < row.Center + row.Height / 2.0);

    [Fact]
    public void The_planned_cut_through_a_row_moves_into_the_whitespace_and_keeps_tile_count_and_overlap()
    {
        var rows = Rows();
        var planned = Options.Plan(Width, SegmentHeight);
        Assert.Equal([new TranscriptionBand(0, 948), new TranscriptionBand(852, 948)], planned);
        Assert.True(Crosses(rows, 948) && Crosses(rows, 852), "the planned edges cut printed rows");

        var (bands, trace) = Place(rows);

        Assert.Equal("tiles-v2", trace.Version);
        Assert.Equal(["gap"], trace.Cuts);
        Assert.Equal(2, bands.Count);
        Assert.Equal(0, bands[0].Top);
        Assert.Equal(SegmentHeight, bands[1].Top + bands[1].Height);
        var (bottom, top) = (bands[0].Top + bands[0].Height, bands[1].Top);
        Assert.False(Crosses(rows, bottom), $"upper tile edge {bottom} cuts a row");
        Assert.False(Crosses(rows, top), $"lower tile edge {top} cuts a row");
        Assert.InRange(bottom - top, Options.OverlapPixels / 2, Options.OverlapPixels + 48);
        Assert.All(bands, band => Assert.True(band.Height <= Math.Max(948, (int)(Width * Options.MaxAspect))));
    }

    [Fact]
    public void Tilted_rows_are_cut_in_the_gap_at_their_middle_where_only_their_ends_are_clipped()
    {
        // Two degrees over a 560 px row: every horizontal line in the overlap reaches the end of a row, but the line in the gap
        // at the middle of the rows only clips their ends (about a third of a row), far less than the planned cut through a row.
        var rows = Rows();
        var (bands, trace) = Place(rows, angle: 2);
        Assert.Equal(["gap:tilted-rows-clipped"], trace.Cuts);
        var middle = Width / 2.0;
        foreach (var edge in new[] { bands[0].Top + bands[0].Height, bands[1].Top })
        {
            // At the middle of the page the edge lies in the whitespace between two rows.
            var centres = rows.Select(row => RotatedCenter(row with { Start = (int)middle, Amount = false, End = (int)middle }, SegmentHeight, 2)).ToArray();
            Assert.DoesNotContain(centres, centre => Math.Abs(centre - edge) < 7);
        }
        Assert.InRange(bands[0].Top + bands[0].Height - bands[1].Top, Options.OverlapPixels / 2, Options.OverlapPixels + 48);
    }

    [Fact]
    public void Rows_too_tilted_for_any_horizontal_cut_keep_the_planned_cut_and_say_why()
    {
        // Three degrees over a 560 px row: any horizontal line cuts some row deeper than half its height.
        var (bands, trace) = Place(Rows(), angle: 3);
        Assert.Equal(Options.Plan(Width, SegmentHeight), bands);
        Assert.Equal(["fixed:no-gap"], trace.Cuts);
        Assert.Equal("tiles-v2", trace.Version);
    }

    [Fact]
    public void A_page_without_printed_rows_keeps_the_planned_cut()
    {
        var (bands, trace) = Place([]);
        Assert.Equal(Options.Plan(Width, SegmentHeight), bands);
        Assert.Equal(["fixed:no-rows"], trace.Cuts);
    }

    [Fact]
    public async Task The_transcriber_receives_tiles_cut_in_the_whitespace_and_the_merge_records_the_tiling()
    {
        var rows = Rows();
        var heights = new List<int>();
        var result = await ReceiptTranscription.ReadAsync(new AiImage(Render(rows, SegmentHeight), "image/jpeg"), Options, (image, _) =>
        {
            using var bitmap = SKBitmap.Decode(image.Bytes.ToArray());
            heights.Add(bitmap.Height);
            return Task.FromResult(AiResult<AiReceiptLayout>.Success(new AiReceiptLayout([new AiLayoutLine($"TILE {heights.Count}", null)], false)));
        }, default);

        var (bands, _) = Place(rows);
        Assert.Equal(bands.Select(band => band.Height), heights);
        Assert.Equal("tiles-v2", result.Value!.Tiling!.Version);
        Assert.Equal(["gap"], result.Value.Tiling.Cuts);
        Assert.Equal(2, result.Value.TileCount);
    }

    // ---- merge by sequence ---------------------------------------------------------------------------------------------------

    // A 1080 x 1920 segment read in two tiles overlapping by 96 px (912..1008), the middle at 960; rows of 24 px.
    private static readonly TranscriptionBand Upper = new(0, 1008);
    private static readonly TranscriptionBand Lower = new(912, 1008);

    private static AiLayoutLine At(string text, decimal centerPx, TranscriptionBand tile, AiBoxQuality quality = AiBoxQuality.Estimated)
        => new(text, new AiBoundingBox(.1m, (centerPx - 12 - tile.Top) / tile.Height, .8m, 24m / tile.Height), quality);

    private static AiReceiptLayout Merge(AiLayoutLine[] upper, AiLayoutLine[] lower)
        => ReceiptTranscription.Merge([new TileLayout(Upper, new AiReceiptLayout(upper, false)), new TileLayout(Lower, new AiReceiptLayout(lower, false))], 1920);

    private static string[] Codes(AiReceiptLayout layout) => [.. layout.Lines.SelectMany(line => line.Conflicts ?? []).Select(conflict => conflict.Code)];

    private static readonly string[] Overlap = ["LATTE INTERO 1,29", "PANE COMUNE 2,10", "MELE ROSSE 3,05", "RISO FINO 1,80"];
    private static readonly decimal[] Centers = [924, 948, 972, 996];

    [Theory]
    [InlineData(-0.9)]
    [InlineData(-0.6)]
    [InlineData(0.6)]
    [InlineData(0.9)]
    public void Estimated_strips_of_the_two_tiles_offset_by_most_of_a_row_pair_by_sequence(double offset)
    {
        // Both tiles read the four overlap rows as an even split; the lower tile's split is off by most of a row, so each of its
        // reads sits at the place of a neighbouring row. Pairing by place alone would take every row for its neighbour.
        var shift = (decimal)offset * 24;
        var merged = Merge(
            [At("TESTATA", 100, Upper), .. Overlap.Select((text, index) => At(text, Centers[index], Upper))],
            [.. Overlap.Select((text, index) => At(text, Centers[index] + shift, Lower)), At("TOTALE 8,24", 1500, Lower)]);

        Assert.Equal(["TESTATA", .. Overlap, "TOTALE 8,24"], merged.Lines.Select(line => line.Text));
        Assert.Empty(Codes(merged));
        Assert.False(merged.Incomplete);
    }

    [Fact]
    public void Identical_estimated_rows_in_the_overlap_stay_as_many_rows_as_were_printed()
    {
        var shift = .5m * 24;
        var merged = Merge(
            [.. Centers.Take(3).Select(center => At("ACQUA 0,50", center, Upper))],
            [.. Centers.Take(3).Select(center => At("ACQUA 0,50", center + shift, Lower))]);
        Assert.Equal(3, merged.Lines.Count);
        Assert.All(merged.Lines, line => Assert.Equal("ACQUA 0,50", line.Text));
        Assert.Empty(Codes(merged));
    }

    [Fact]
    public void Equal_text_far_apart_is_never_one_row()
    {
        // The same text at 924 (upper tile) and 996 (lower tile), three rows apart: two printed rows, both kept.
        var merged = Merge([At("ACQUA 0,50", 924, Upper)], [At("ACQUA 0,50", 996, Lower)]);
        Assert.Equal(2, merged.Lines.Count);
        Assert.Empty(Codes(merged));
    }

    [Fact]
    public void An_estimated_neighbour_at_the_same_place_is_not_taken_for_the_row()
    {
        // The lower tile missed MELE and its even split put RISO at MELE's place: RISO is not MELE's other read.
        var merged = Merge(
            [.. Overlap.Select((text, index) => At(text, Centers[index], Upper))],
            [At(Overlap[0], Centers[0], Lower), At(Overlap[1], Centers[1], Lower), At(Overlap[3], Centers[2], Lower)]);
        Assert.Equal(Overlap, merged.Lines.Select(line => line.Text));
        Assert.DoesNotContain(AiEvidenceConflictCodes.TileEconomicDisagreement, Codes(merged));
        Assert.DoesNotContain(AiEvidenceConflictCodes.TileReadDisagreement, Codes(merged));
    }

    [Fact]
    public void A_discordant_read_of_the_same_estimated_row_is_still_a_conflict()
    {
        var merged = Merge([At("RISO FINO 1,80", 970, Upper)], [At("RISO FINO 1,08", 990, Lower)]);
        var line = Assert.Single(merged.Lines);
        Assert.Equal(AiEvidenceConflictCodes.TileEconomicDisagreement, Assert.Single(line.Conflicts!).Code);
        Assert.True(merged.Incomplete);
    }
}

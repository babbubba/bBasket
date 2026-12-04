using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using Xunit;

namespace bBasket.Api.Tests.Extraction;

/// <summary>
/// EVR1 (architecture review m1/m7, coordinator addendum A): tile merge of a 1080x1920 segment read in two tiles overlapping by
/// 96 px (cut at y = 960). An economic disagreement needs a difference of the printed money amounts (same tokenizer as the
/// evidence), not of the structure; misaligned tiles never drop a distinct row silently. Synthetic rows only.
/// </summary>
public sealed class ReceiptTileMergeIntegrityTests
{
    private static readonly TranscriptionBand Upper = new(0, 1008);
    private static readonly TranscriptionBand Lower = new(912, 1008);
    private const int SegmentHeight = 1920;

    private static AiLayoutLine At(string text, decimal centerPx, TranscriptionBand tile, decimal x = .1m, decimal width = .5m,
        decimal heightPx = 24, AiBoxQuality quality = AiBoxQuality.Detected)
        => new(text, new AiBoundingBox(x, (centerPx - heightPx / 2 - tile.Top) / tile.Height, width, heightPx / tile.Height)) { Quality = quality };

    private static AiLayoutLine Row(decimal centerPx, TranscriptionBand tile, params string[] cells)
        => At(string.Join(' ', cells.Where(cell => cell.Length > 0)), centerPx, tile, width: .8m) with { Role = AiLayoutRole.TableRow, Cells = cells };

    private static AiReceiptLayout Merge(AiLayoutLine[] upper, AiLayoutLine[] lower)
        => ReceiptTranscription.Merge([new TileLayout(Upper, new AiReceiptLayout(upper, false)), new TileLayout(Lower, new AiReceiptLayout(lower, false))],
            SegmentHeight);

    private static string[] Codes(AiReceiptLayout layout) => [.. layout.Lines.SelectMany(line => line.Conflicts ?? []).Select(conflict => conflict.Code)];

    [Theory]
    [InlineData(956, 964)]
    [InlineData(964, 956)]
    [InlineData(966, 958)]
    public void A_table_row_and_the_same_row_read_as_separate_text_boxes_with_identical_amounts_is_no_economic_disagreement(int upperPx, int lowerPx)
    {
        // Upper tile: one TableRow with cells. Lower tile: the same printed row as two Text boxes (label left, amount right).
        var merged = Merge([At("ALFA", 100, Upper), Row(upperPx, Upper, "TOTALE COMPLESSIVO", "28,05")],
            [At("TOTALE COMPLESSIVO", lowerPx, Lower, .1m, .5m), At("28,05", lowerPx, Lower, .7m, .2m), At("DELTA", 1500, Lower)]);

        Assert.DoesNotContain(AiEvidenceConflictCodes.TileEconomicDisagreement, Codes(merged));
        Assert.DoesNotContain(AiEvidenceConflictCodes.TileRowDuplicated, Codes(merged));
        Assert.False(merged.Incomplete);
        // The printed amount survives exactly once, whichever read is kept.
        var amounts = merged.Lines.SelectMany(line => ReceiptEvidence.Read(line.Text)).Where(token => token.Form == "money").ToArray();
        Assert.Single(amounts);
        Assert.Equal(28.05m, amounts[0].Value);
        Assert.Equal("ALFA", merged.Lines[0].Text);
        Assert.Equal("DELTA", merged.Lines[^1].Text);
    }

    [Fact]
    public void A_structural_difference_with_different_amounts_is_still_an_economic_disagreement()
    {
        var merged = Merge([Row(956, Upper, "TOTALE COMPLESSIVO", "28,05")],
            [At("TOTALE COMPLESSIVO", 964, Lower, .1m, .5m), At("28,50", 964, Lower, .7m, .2m)]);
        Assert.Contains(AiEvidenceConflictCodes.TileEconomicDisagreement, Codes(merged));
        Assert.True(merged.Incomplete);
        Assert.Single(merged.Lines.SelectMany(line => ReceiptEvidence.Read(line.Text)), token => token.Form == "money");
    }

    [Fact]
    public void Money_comparison_uses_the_evidence_tokenizer_signs_included()
    {
        // A discount read with a trailing minus by one tile and a leading minus by the other: the same amount.
        var same = Merge([At("SCONTO CARTA 1,00-", 968, Upper)], [At("SCONTO CARTA -1,00", 970, Lower)]);
        Assert.DoesNotContain(AiEvidenceConflictCodes.TileEconomicDisagreement, Codes(same));
        // The minus lost by one tile changes the amount.
        var sign = Merge([At("SCONTO CARTA 1,00-", 968, Upper)], [At("SCONTO CARTA 1,00", 970, Lower)]);
        Assert.Contains(AiEvidenceConflictCodes.TileEconomicDisagreement, Codes(sign));
    }

    [Theory]
    [InlineData(0.40)]
    [InlineData(0.45)]
    [InlineData(0.49)]
    public void Estimated_tiles_misaligned_by_almost_half_a_row_never_drop_a_distinct_row_silently(double misalignment)
    {
        // Contiguous rows of 24 px in the overlap; the lower tile reads every box shifted down by a fraction of a row and misses
        // row C entirely (the cut drops the upper read of C, below the middle).
        var shift = (decimal)misalignment * 24;
        string[] texts = ["RIGA A 1,00", "RIGA B 2,00", "RIGA C 3,00", "RIGA D 4,00"];
        decimal[] centers = [924, 948, 972, 996];
        var upper = texts.Select((text, index) => At(text, centers[index], Upper, quality: AiBoxQuality.Estimated)).ToArray();
        var lower = texts.Select((text, index) => (text, index)).Where(item => item.index != 2)
            .Select(item => At(item.text, centers[item.index] + shift, Lower, quality: AiBoxQuality.Estimated)).ToArray();
        var merged = Merge(upper, lower);

        foreach (var text in texts)
            Assert.Equal(1, merged.Lines.Count(line => line.Text == text));
        // Row C exists only in the upper read, on the wrong side of the cut: kept and the layout flagged.
        Assert.True(merged.Incomplete);
        Assert.DoesNotContain(AiEvidenceConflictCodes.TileEconomicDisagreement, Codes(merged));
    }

    // ---- round 2 (mn5): grouped reads compared by word multiset and by the fuller rule, as pairs are ---------------------------

    private static string AssociationOfAlfa(AiReceiptLayout merged)
    {
        var evidence = ReceiptReferenceAssembler.Prepare(merged)!;
        var description = evidence.Fragments.Values.First(fragment => fragment.Text.Contains("ALFA", StringComparison.Ordinal));
        var money = evidence.Tokens.Values.First(token => token.Form == "money" && token.Value == 2.50m);
        var refs = new[] { description.Id, money.FragmentId }.Distinct().ToArray();
        var wire = ReceiptReferenceAssembler.Assemble(evidence,
            new AiReceiptReferences([], [new AiReceiptEventRef("Item", refs, money.Id, null, null, null, null)]),
            new ReceiptSegmentGeometry(0, 0, 1080, 0, 1920, 1));
        return Assert.Single(wire.Lines).AmountAssociation!;
    }

    [Fact]
    public void A_split_read_with_an_extra_vat_letter_box_is_the_fuller_read_without_conflict()
    {
        var merged = Merge([At("ARTICOLO ALFA 2,50", 960, Upper, width: .8m)],
            [At("ARTICOLO ALFA", 962, Lower, .1m, .4m), At("2,50", 962, Lower, .7m, .1m), At("A", 962, Lower, .85m, .03m)]);
        Assert.Empty(Codes(merged));
        Assert.False(merged.Incomplete);
        Assert.Single(merged.Lines.SelectMany(line => ReceiptEvidence.Read(line.Text)), token => token.Form == "money");
        Assert.Equal("Verified", AssociationOfAlfa(merged));
    }

    [Fact]
    public void A_split_read_whose_boxes_are_in_another_order_is_the_same_read()
    {
        var merged = Merge([At("ARTICOLO ALFA 2,50 A", 960, Upper, width: .8m)],
            [At("ARTICOLO ALFA", 962, Lower, .1m, .4m), At("A", 962, Lower, .6m, .03m), At("2,50", 962, Lower, .7m, .1m)]);
        Assert.Empty(Codes(merged));
        Assert.False(merged.Incomplete);
        Assert.Equal("Verified", AssociationOfAlfa(merged));
    }

    [Fact]
    public void A_split_read_with_a_different_word_is_still_a_read_disagreement()
    {
        var merged = Merge([At("ARTICOLO ALFA 2,50", 960, Upper, width: .8m)],
            [At("ARTICOLO ALFO", 962, Lower, .1m, .4m), At("2,50", 962, Lower, .7m, .1m)]);
        Assert.Contains(AiEvidenceConflictCodes.TileReadDisagreement, Codes(merged));
        Assert.DoesNotContain(AiEvidenceConflictCodes.TileEconomicDisagreement, Codes(merged));
    }

    [Fact]
    public void Misaligned_tiles_reading_every_row_keep_each_row_once_without_conflicts()
    {
        var shift = .45m * 24;
        string[] texts = ["RIGA A 1,00", "RIGA B 2,00", "RIGA C 3,00", "RIGA D 4,00"];
        decimal[] centers = [924, 948, 972, 996];
        var merged = Merge(texts.Select((text, index) => At(text, centers[index], Upper, quality: AiBoxQuality.Estimated)).ToArray(),
            texts.Select((text, index) => At(text, centers[index] + shift, Lower, quality: AiBoxQuality.Estimated)).ToArray());
        Assert.Equal(texts, merged.Lines.Select(line => line.Text));
        Assert.Empty(Codes(merged));
        Assert.False(merged.Incomplete);
    }
}

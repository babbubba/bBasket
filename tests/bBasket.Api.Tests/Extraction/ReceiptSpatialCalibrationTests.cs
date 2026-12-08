using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using Xunit;

namespace bBasket.Api.Tests.Extraction;

/// <summary>
/// EVR1 (architecture review M1/m2/M2): calibration of the spatial rule with realistic noise. "Same row" must be demonstrable for
/// Refined and Detected boxes whose heights and offsets differ by about 10 %, distinct contiguous or slightly overlapping rows must
/// never be the same row, and Estimated boxes stay the conservative case (never a false Verified nor a false Conflict).
/// </summary>
public sealed class ReceiptSpatialCalibrationTests
{
    private const decimal H = .02m;

    private static EvidenceLine Box(string id, decimal top, string quality, decimal height = H)
        => new(id, int.Parse(id[1..], System.Globalization.CultureInfo.InvariantCulture), id, new AiBoundingBox(.1m, top, .3m, height), quality);

    public static TheoryData<string> Precise => new() { "Refined", "Detected" };

    [Fact]
    public void Spatial_v2_tolerances_follow_the_box_quality()
    {
        Assert.Equal("spatial-v2", ReceiptSpatialRules.Version);
        Assert.Equal((.10m, .15m, .50m, .50m), (ReceiptSpatialRules.Tolerance("Refined"), ReceiptSpatialRules.Tolerance("Detected"),
            ReceiptSpatialRules.Tolerance("Estimated"), ReceiptSpatialRules.Tolerance(null)));
    }

    [Theory]
    [MemberData(nameof(Precise))]
    public void The_same_printed_row_with_ten_percent_noise_is_surely_one_row(string quality)
    {
        // Heights +-10 % and vertical offsets +-10 % of the height, in every combination.
        foreach (var heightA in new[] { .9m * H, H, 1.1m * H })
        foreach (var heightB in new[] { .9m * H, H, 1.1m * H })
        foreach (var offset in new[] { -.1m * H, 0m, .1m * H })
        {
            var a = Box("L1", .10m, quality, heightA);
            var b = Box("L2", .10m + offset + (heightA - heightB) / 2, quality, heightB);
            Assert.True(ReceiptSpatialRules.SameRow(a, b), $"{quality} h={heightA}/{heightB} offset={offset}");
        }
    }

    [Theory]
    [MemberData(nameof(Precise))]
    public void Contiguous_and_slightly_overlapping_rows_are_surely_distinct(string quality)
    {
        foreach (var height in new[] { .9m * H, H, 1.1m * H })
        foreach (var overlap in new[] { 0m, .1m * H })
        {
            var a = Box("L1", .10m, quality, H);
            var b = Box("L2", .10m + H - overlap, quality, height);
            Assert.False(ReceiptSpatialRules.SameRow(a, b), $"{quality} h={height} overlap={overlap}");
            Assert.True(ReceiptSpatialRules.Above(a, b));
        }
    }

    [Fact]
    public void Estimated_boxes_stay_conservative_for_noisy_same_rows_and_for_contiguous_rows()
    {
        // Noisy same row: uncertain. Contiguous rows: uncertain. Never a false "same" nor a false "distinct".
        Assert.Null(ReceiptSpatialRules.SameRow(Box("L1", .10m, "Estimated"), Box("L2", .10m + .1m * H, "Estimated")));
        Assert.Null(ReceiptSpatialRules.SameRow(Box("L1", .10m, "Estimated"), Box("L2", .10m, "Estimated", 1.1m * H)));
        Assert.Null(ReceiptSpatialRules.SameRow(Box("L1", .10m, "Estimated"), Box("L2", .10m + H, "Estimated")));
        // Mixed qualities: the Estimated side keeps the pair conservative.
        Assert.Null(ReceiptSpatialRules.SameRow(Box("L1", .10m, "Detected"), Box("L2", .10m, "Estimated")));
        Assert.Null(ReceiptSpatialRules.SameRow(Box("L1", .10m, "Refined"), Box("L2", .10m + H, "Estimated")));
        // Far apart rows are distinct whatever the quality.
        Assert.False(ReceiptSpatialRules.SameRow(Box("L1", .10m, "Estimated"), Box("L2", .15m, "Estimated")));
    }

    [Theory]
    [MemberData(nameof(Precise))]
    public void Half_a_row_apart_is_uncertain_never_decided(string quality)
        => Assert.Null(ReceiptSpatialRules.SameRow(Box("L1", .10m, quality), Box("L2", .10m + .5m * H, quality)));

    [Fact]
    public void The_nominal_visual_row_used_to_reach_a_named_token_is_the_rule_of_the_visual_rows()
    {
        // One rule (m2): at least half the smaller height of overlap, no tolerance, no position = never on the row.
        Assert.True(ReceiptSpatialRules.NominalSameRow(Box("L1", .10m, "Estimated"), Box("L2", .10m + .5m * H, "Estimated")));
        Assert.False(ReceiptSpatialRules.NominalSameRow(Box("L1", .10m, "Refined"), Box("L2", .10m + .51m * H, "Refined")));
        Assert.False(ReceiptSpatialRules.NominalSameRow(Box("L1", .10m, "Refined"), new EvidenceLine("L2", 2, "x", null)));
        var rows = ReceiptSpatialRules.VisualRows([Box("L1", .10m, "Refined"), Box("L2", .101m, "Refined"), Box("L3", .13m, "Refined")]);
        Assert.Equal(("R1", "R1", "R2"), (rows["L1"], rows["L2"], rows["L3"]));
    }

    // ---- assembler with noisy boxes ----------------------------------------------------------------------------------------------

    private static readonly ReceiptSegmentGeometry Geometry = new(0, 0, 1000, 0, 1000, 1);

    [Theory]
    [InlineData("Refined")]
    [InlineData("Detected")]
    public void A_price_box_beside_its_description_with_realistic_noise_is_verified_and_a_missing_amount_is_recovered(string quality)
    {
        var sheet = new ReceiptAmountIntegrityTests.Sheet();
        var description = sheet.Line("ARTICOLO ALFA", .100m, quality: quality, height: .021m);
        var price = sheet.Line("2,50", .102m, .7m, quality, .019m);
        var amount = sheet.Money(price, "2,50");
        var other = sheet.Line("ARTICOLO BETA", .121m, quality: quality, height: .02m);
        var otherPrice = sheet.Line("1,20", .1195m, .7m, quality, .021m);
        sheet.Money(otherPrice, "1,20");
        var value = sheet.Run([], new AiReceiptEventRef("Item", [description, price], amount, null, null, null, null),
            new AiReceiptEventRef("Item", [other], null, null, null, null, null));

        Assert.Equal(["2.50", "1.20"], value.Lines.Select(line => line.LineAmount));
        Assert.All(value.Lines, line => Assert.Equal(nameof(AiAmountAssociation.Verified), line.AmountAssociation));
        Assert.Contains(ReceiptExtractionWarnings.AmountFromVisualRow, value.Warnings);
        Assert.Empty(value.Anomalies!);
    }

    [Fact]
    public void A_native_multi_line_item_with_refined_boxes_at_a_realistic_pitch_is_verified_and_with_estimated_boxes_is_not()
    {
        // Native text region of three printed rows: description, "quantity x unit price amount", next article. Refined boxes are
        // the ink bands found by the refiner (text height 0.018, pitch 0.024); Estimated boxes are the even split of the region.
        static AiReceiptWireExtraction Run(string quality, decimal height, decimal pitch)
        {
            var sheet = new ReceiptAmountIntegrityTests.Sheet();
            var name = sheet.Line("FORMAGGIO DI PROVA", .100m, quality: quality, height: height);
            var detail = sheet.Line("0,350 kg x 12,00 EUR/kg 4,20", .100m + pitch, quality: quality, height: height);
            var quantity = sheet.Token(detail, "0,350", "decimal", .350m);
            var unit = sheet.Money(detail, "12,00");
            sheet.Token(detail, "EUR", "currency", null);
            var amount = sheet.Money(detail, "4,20");
            var next = sheet.Line("CRACKER IMMAGINARI 1,35", .100m + 2 * pitch, quality: quality, height: height);
            var nextAmount = sheet.Money(next, "1,35");
            return sheet.Run([], new AiReceiptEventRef("Item", [name, detail], amount, quantity, unit, null, null),
                new AiReceiptEventRef("Item", [next], nextAmount, null, null, null, null));
        }

        var refined = Run("Refined", .018m, .024m);
        Assert.Equal(["4.20", "1.35"], refined.Lines.Select(line => line.LineAmount));
        Assert.All(refined.Lines, line => Assert.Equal(nameof(AiAmountAssociation.Verified), line.AmountAssociation));
        Assert.Empty(refined.Anomalies!);

        var estimated = Run("Estimated", .024m, .024m);
        Assert.Equal(["4.20", "1.35"], estimated.Lines.Select(line => line.LineAmount));
        Assert.Equal([nameof(AiAmountAssociation.Unverified), nameof(AiAmountAssociation.Verified)],
            estimated.Lines.Select(line => line.AmountAssociation));
        Assert.Empty(estimated.Anomalies!);
    }
}

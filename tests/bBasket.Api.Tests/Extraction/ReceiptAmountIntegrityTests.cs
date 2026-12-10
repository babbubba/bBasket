using System.Globalization;
using bBasket.Domain.Pricing;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using Xunit;

namespace bBasket.Api.Tests.Extraction;

/// <summary>
/// EVR1 regressions of the economic and architecture reviews of ADR-36 (spatial amount association). The probes of the economic
/// review are turned into assertions: an amount is Verified only on its own printed row, a reconciling total never upgrades a
/// misassociated amount, nothing printed is dropped silently. Evidence is built directly (separate description and price boxes,
/// tokens with their cell). All content is invented: fictional articles and amounts, no real receipt.
/// </summary>
public sealed class ReceiptAmountIntegrityTests
{
    private static readonly ReceiptSegmentGeometry Geometry = new(0, 0, 1000, 0, 1000, 1);

    // Printed rows 0.05 apart, boxes 0.02 high.
    private static decimal Row(int index) => .10m + .05m * index;
    private const decimal PriceColumn = .7m;
    private const string Verified = nameof(AiAmountAssociation.Verified);
    private const string Unverified = nameof(AiAmountAssociation.Unverified);
    private const string Conflict = nameof(AiAmountAssociation.Conflict);

    internal sealed class Sheet
    {
        public readonly Dictionary<string, EvidenceLine> Lines = new(StringComparer.Ordinal);
        public readonly Dictionary<string, EvidenceToken> Tokens = new(StringComparer.Ordinal);

        public string Line(string text, decimal? top, decimal x = .1m, string quality = "Detected", decimal height = .02m,
            AiEvidenceConflict[]? conflicts = null)
        {
            var id = $"L{Lines.Count + 1}";
            Lines.Add(id, new EvidenceLine(id, Lines.Count + 1, text, top is { } y ? new AiBoundingBox(x, y, .3m, height) : null, quality,
                Conflicts: conflicts));
            return id;
        }

        public string Token(string line, string printed, string form, decimal? value)
        {
            var id = $"N{Tokens.Count + 1}";
            Tokens.Add(id, new EvidenceToken(id, line, printed, form, value));
            return id;
        }

        public string Money(string line, string printed)
        {
            var negative = printed.EndsWith('-') || printed.StartsWith('-');
            var value = decimal.Parse(printed.Trim('-').Replace(',', '.'), CultureInfo.InvariantCulture);
            return Token(line, printed, "money", negative ? -value : value);
        }

        public (string Description, string Price, string Amount) Article(string text, string price, decimal? top, string quality = "Detected")
        {
            var description = Line(text, top, quality: quality);
            var priceLine = Line(price, top, PriceColumn, quality);
            return (description, priceLine, Money(priceLine, price));
        }

        public ReceiptEvidence Evidence => new(Lines, Tokens, false);

        public AiReceiptWireExtraction Run(AiReceiptFactRef[] facts, params AiReceiptEventRef[] events)
            => ReceiptReferenceAssembler.Assemble(Evidence, new AiReceiptReferences(facts, events), Geometry);
    }

    private static AiReceiptEventRef Ev(string kind, string[] refs, string? amount, string? method = null)
        => new(kind, refs, amount, null, null, null, method);

    private static void NoVerifiedLine(AiReceiptWireExtraction value)
        => Assert.All(value.Lines, line => Assert.NotEqual(Verified, line.AmountAssociation));

    // ---- B1 (a)-(d): every evidence fragment counts, amount-only claims, double citation, uncited text on the amount row ----------

    [Fact]
    public void Probe1_an_amount_only_claim_on_another_claims_row_is_a_conflict_and_a_stacked_amount_beside_uncited_text_is_not_verified()
    {
        var s = new Sheet();
        var pane = s.Line("PANE", Row(0));
        var panePrice = s.Line("1,20", Row(0), PriceColumn);
        var paneAmount = s.Money(panePrice, "1,20");
        var latte = s.Line("LATTE", Row(1));
        var lattePrice = s.Line("0,99", Row(1), PriceColumn);
        var latteAmount = s.Money(lattePrice, "0,99");
        var totalLabel = s.Line("TOTALE", Row(3));
        var totalPrice = s.Line("2,19", Row(3), PriceColumn);
        var totalAmount = s.Money(totalPrice, "2,19");
        // The total reconciles (1,20 + 0,99): reconciling is not being right.
        var value = s.Run([new("Total", [totalLabel, totalPrice], totalAmount)],
            Ev("Item", [pane, lattePrice], latteAmount), Ev("Item", [panePrice], paneAmount));

        NoVerifiedLine(value);
        Assert.Equal((Unverified, "0.99"), (value.Lines[0].AmountAssociation, value.Lines[0].LineAmount));
        Assert.Equal((Conflict, (string?)null), (value.Lines[1].AmountAssociation, value.Lines[1].LineAmount));
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.AmountAssociationConflict &&
            anomaly.Reason == ReceiptSpatialRules.AmountOnForeignRow && anomaly.AmountText == "1,20");
        // LATTE, printed on the row of the accepted amount 0,99 and cited by nothing, is reported.
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.UncitedRow &&
            anomaly.Reason == ReceiptAnomalyReasons.UncitedTextOnAmountRow && anomaly.FragmentIds.Contains(latte));
        Assert.True(value.Coverage.Incomplete);
    }

    [Fact]
    public void Probe1b_an_uncited_description_losing_its_amount_to_another_row_is_reported_and_the_amount_is_not_verified()
    {
        var s = new Sheet();
        var pane = s.Line("PANE", Row(0));
        var latte = s.Line("LATTE", Row(1));
        var lattePrice = s.Line("0,99", Row(1), PriceColumn);
        var latteAmount = s.Money(lattePrice, "0,99");
        var totalLabel = s.Line("TOTALE", Row(3));
        var totalPrice = s.Line("0,99", Row(3), PriceColumn);
        var totalAmount = s.Money(totalPrice, "0,99");
        var value = s.Run([new("Total", [totalLabel, totalPrice], totalAmount)], Ev("Item", [pane, lattePrice], latteAmount));

        Assert.Equal(Unverified, Assert.Single(value.Lines).AmountAssociation);
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.UncitedRow && anomaly.FragmentIds.Contains(latte));
        Assert.True(value.Coverage.Incomplete);
    }

    [Fact]
    public void A_stacked_amount_is_verified_only_below_its_own_text_with_nothing_foreign_between()
    {
        // Clean stack: description, then its amount alone on the next row.
        var clean = new Sheet();
        var description = clean.Line("ARTICOLO DELTA", Row(0));
        var price = clean.Line("3,00", Row(1), PriceColumn);
        var amount = clean.Money(price, "3,00");
        Assert.Equal(Verified, Assert.Single(clean.Run([], Ev("Item", [description, price], amount)).Lines).AmountAssociation);

        // The amount printed above its own description contradicts the reading order of a stack: never Verified.
        var above = new Sheet();
        var abovePrice = above.Line("3,00", Row(0), PriceColumn);
        var aboveAmount = above.Money(abovePrice, "3,00");
        var below = above.Line("ARTICOLO DELTA", Row(1));
        Assert.Equal(Unverified, Assert.Single(above.Run([], Ev("Item", [below, abovePrice], aboveAmount)).Lines).AmountAssociation);

        // Uncited text printed between the description and the stacked amount: never Verified.
        var between = new Sheet();
        var first = between.Line("ARTICOLO DELTA", Row(0));
        between.Line("PROMO ESTATE", Row(1));
        var far = between.Line("3,00", Row(2), PriceColumn);
        var farAmount = between.Money(far, "3,00");
        NoVerifiedLine(between.Run([], Ev("Item", [first, far], farAmount)));
    }

    [Fact]
    public void Probe4_a_discount_whose_amount_is_on_an_uncited_articles_row_is_reported()
    {
        var s = new Sheet();
        var a = s.Article("ARTICOLO ALFA", "2,50", Row(0));
        var discLabel = s.Line("SCONTO", Row(1));
        var other = s.Line("ARTICOLO BETA", Row(2));
        var op = s.Line("0,50-", Row(2), PriceColumn);
        var oa = s.Money(op, "0,50-");
        var value = s.Run([], Ev("Item", [a.Description, a.Price], a.Amount), Ev("Discount", [discLabel, op], oa));

        Assert.Contains(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.UncitedRow && anomaly.FragmentIds.Contains(other));
        Assert.True(value.Coverage.Incomplete);
    }

    [Fact]
    public void Probe5_the_same_row_cited_by_two_items_is_an_anomaly_and_neither_line_is_verified()
    {
        var s = new Sheet();
        var pane = s.Line("PANE", Row(0));
        var pp = s.Line("1,20", Row(0), PriceColumn);
        var pa = s.Money(pp, "1,20");
        s.Line("LATTE", Row(1));
        var lp = s.Line("0,99", Row(1), PriceColumn);
        var la = s.Money(lp, "0,99");
        var tl = s.Line("TOTALE", Row(3));
        var tp = s.Line("2,19", Row(3), PriceColumn);
        var ta = s.Money(tp, "2,19");
        var value = s.Run([new("Total", [tl, tp], ta)], Ev("Item", [pane, pp], pa), Ev("Item", [pane, lp], la));

        Assert.Equal(2, value.Lines.Count);
        NoVerifiedLine(value);
        var twice = value.Anomalies!.Where(anomaly => anomaly.Reason == ReceiptAnomalyReasons.RowCitedByTwoEvents).ToArray();
        Assert.Equal(2, twice.Length);
        Assert.All(twice, anomaly => Assert.Equal(ReceiptAnomalyCodes.AmountAssociationConflict, anomaly.Code));
        Assert.Equal(new[] { string.Join(',', pane, pp), string.Join(',', pane, lp) }, twice.Select(anomaly => string.Join(',', anomaly.FragmentIds)));
        Assert.True(value.Coverage.Incomplete);
    }

    [Fact]
    public void Uncited_text_on_the_row_of_an_amount_printed_beside_its_own_description_is_a_warning_only()
    {
        var s = new Sheet();
        var a = s.Article("ARTICOLO ALFA", "2,50", Row(0));
        s.Line("A", Row(0), .5m);
        var value = s.Run([], Ev("Item", [a.Description, a.Price], a.Amount));

        Assert.Equal(Verified, Assert.Single(value.Lines).AmountAssociation);
        Assert.Contains(ReceiptExtractionWarnings.UncitedTextOnAmountRow, value.Warnings);
        Assert.Empty(value.Anomalies!);
    }

    // ---- M1/M4, m5: reading conflicts demote the line and are linked to it --------------------------------------------------------

    [Fact]
    public void Probe2_economic_reading_conflicts_on_a_cited_row_demote_the_line_and_are_linked_to_it()
    {
        var s = new Sheet();
        var row = s.Line("ARTICOLO ALFA 2,50", Row(0), conflicts: [new(AiEvidenceConflictCodes.TileEconomicDisagreement, "ARTICOLO ALFA 2,60")]);
        var amount = s.Money(row, "2,50");
        var text = s.Line("ARTICOLO BETA 1,20", Row(1), conflicts: [new(AiEvidenceConflictCodes.AmountOnlyInText, "ARTICOLO BETA 1,30")]);
        var beta = s.Money(text, "1,20");
        var desc = s.Line("ARTICOLO GAMMA 3,00", Row(2), conflicts: [new(AiEvidenceConflictCodes.TileReadDisagreement, "ARTICOLO DELTA 3,00")]);
        var gamma = s.Money(desc, "3,00");
        var twice = s.Line("ARTICOLO EPSILON 0,80", Row(3), conflicts: [new(AiEvidenceConflictCodes.TileRowDuplicated, "ARTICOLO EPSILON 0,80 X")]);
        var epsilon = s.Money(twice, "0,80");
        var value = s.Run([], Ev("Item", [row], amount), Ev("Item", [text], beta), Ev("Item", [desc], gamma), Ev("Item", [twice], epsilon));

        Assert.Equal(4, value.Lines.Count);
        Assert.All(value.Lines, line => Assert.Equal(Unverified, line.AmountAssociation));
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.TileMergeConflict && anomaly.FragmentIds.SequenceEqual([row]));
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.UncoveredAmount && anomaly.FragmentIds.SequenceEqual([text]));
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.TileMergeConflict && anomaly.FragmentIds.SequenceEqual([twice]));
        Assert.Contains(ReceiptExtractionWarnings.TileReadDisagreement, value.Warnings);
    }

    [Fact]
    public void Reading_conflict_anomalies_are_linked_to_the_line_citing_the_fragment()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), lineAb = Guid.NewGuid(), lineC = Guid.NewGuid();
        var lines = new Dictionary<string, Guid>(StringComparer.Ordinal)
        {
            [string.Join(',', new[] { a, b }.Order())] = lineAb, [c.ToString()] = lineC
        };
        Assert.Equal(lineAb, ReceiptExtractionMapper.LinkedLine(ReceiptAnomalyCodes.TileMergeConflict, [b], lines));
        Assert.Equal(lineC, ReceiptExtractionMapper.LinkedLine(ReceiptAnomalyCodes.TileMergeConflict, [c], lines));
        Assert.Equal(lineAb, ReceiptExtractionMapper.LinkedLine(ReceiptAnomalyCodes.UncoveredAmount, [a], lines));
        // A fragment no line cites, or fragments of two lines: never guessed.
        Assert.Null(ReceiptExtractionMapper.LinkedLine(ReceiptAnomalyCodes.UncoveredAmount, [Guid.NewGuid()], lines));
        Assert.Null(ReceiptExtractionMapper.LinkedLine(ReceiptAnomalyCodes.TileMergeConflict, [a, c], lines));
    }

    [Fact]
    public void A_transcriber_text_disagreeing_with_its_cells_in_words_only_is_a_warning_not_an_uncovered_amount()
    {
        var s = new Sheet();
        var row = s.Line("ARTICOLO ALFA 2,50", Row(0), conflicts: [new(AiEvidenceConflictCodes.TextCellsDisagree, "ARTIC0LO ALFA 2,50")]);
        var amount = s.Money(row, "2,50");
        var value = s.Run([], Ev("Item", [row], amount));

        Assert.Empty(value.Anomalies!);
        Assert.Contains(ReceiptExtractionWarnings.TextCellsDisagree, value.Warnings);
        Assert.Equal(Verified, Assert.Single(value.Lines).AmountAssociation);
        Assert.False(value.Coverage.Incomplete);
    }

    // ---- M2: Info absorbing an economic row ------------------------------------------------------------------------------------------

    [Fact]
    public void Probe3_informational_rows_absorbing_economic_rows_before_the_total_are_anomalies_even_when_they_cancel_out()
    {
        var s = new Sheet();
        var a = s.Article("ARTICOLO ALFA", "2,50", Row(0));
        var gift = s.Article("OMAGGIO BETA", "1,00", Row(1));
        var discount = s.Article("SCONTO OMAGGIO", "1,00-", Row(2));
        var total = s.Article("TOTALE", "2,50", Row(4));
        var value = s.Run([new("Total", [total.Description, total.Price], total.Amount)], Ev("Item", [a.Description, a.Price], a.Amount),
            Ev("Info", [gift.Description, gift.Price], null), Ev("Info", [discount.Description, discount.Price], null));

        var absorbed = value.Anomalies!.Where(anomaly => anomaly.Reason == ReceiptAnomalyReasons.EconomicRowAsInfo).ToArray();
        Assert.Equal(2, absorbed.Length);
        Assert.All(absorbed, anomaly => Assert.Equal(ReceiptAnomalyCodes.UncoveredAmount, anomaly.Code));
        Assert.Equal(["1,00", "1,00-"], absorbed.Select(anomaly => anomaly.AmountText));
        Assert.True(value.Coverage.Incomplete);
    }

    [Fact]
    public void An_informational_row_holding_exactly_the_missing_amount_is_an_anomaly_and_a_loyalty_line_is_not()
    {
        var s = new Sheet();
        var a = s.Article("ARTICOLO ALFA", "2,50", Row(0));
        var b = s.Article("ARTICOLO BETA", "1,20", Row(1));
        var points = s.Article("PUNTI MATURATI", "12,00", Row(2));
        var total = s.Article("TOTALE", "3,70", Row(3));
        // The second article read as Info: its amount is exactly the gap between the total and the lines.
        var absorbed = s.Run([new("Total", [total.Description, total.Price], total.Amount)], Ev("Item", [a.Description, a.Price], a.Amount),
            Ev("Info", [b.Description, b.Price], null), Ev("Info", [points.Description, points.Price], null));
        var anomaly = Assert.Single(absorbed.Anomalies!, item => item.Reason == ReceiptAnomalyReasons.EconomicRowAsInfo);
        Assert.Equal("1,20", anomaly.AmountText);

        // Every article cited: the loyalty line explains nothing and stays informational.
        var clean = s.Run([new("Total", [total.Description, total.Price], total.Amount)], Ev("Item", [a.Description, a.Price], a.Amount),
            Ev("Item", [b.Description, b.Price], b.Amount), Ev("Info", [points.Description, points.Price], null));
        Assert.Empty(clean.Anomalies!);
        Assert.False(clean.Coverage.Incomplete);
    }

    [Fact]
    public void A_subtotal_and_a_vat_breakdown_after_the_total_stay_informational()
    {
        var s = new Sheet();
        var a = s.Article("ARTICOLO ALFA", "2,50", Row(0));
        var b = s.Article("ARTICOLO BETA", "1,20", Row(1));
        var subtotal = s.Article("SUBTOTALE", "3,70", Row(2));
        var total = s.Article("TOTALE", "3,70", Row(3));
        var vat = s.Article("DI CUI IVA", "0,34", Row(4));
        var value = s.Run([new("Total", [total.Description, total.Price], total.Amount)],
            Ev("Item", [a.Description, a.Price], a.Amount), Ev("Item", [b.Description, b.Price], b.Amount),
            Ev("Info", [subtotal.Description, subtotal.Price], null), Ev("Info", [vat.Description, vat.Price], null));

        Assert.Empty(value.Anomalies!);
        Assert.All(value.Lines, line => Assert.Equal(Verified, line.AmountAssociation));
        Assert.False(value.Coverage.Incomplete);
    }

    // ---- m2: a total read from the adjacent row is no reconciliation evidence ------------------------------------------------------

    [Fact]
    public void Probe6_a_column_wise_footer_without_boxes_never_gives_the_total_the_value_of_another_label()
    {
        var s = new Sheet();
        var a = s.Line("ARTICOLO ALFA 10,00", null);
        var aa = s.Money(a, "10,00");
        s.Line("SUBTOTALE", null);
        var disc = s.Line("SCONTO", null);
        var tl = s.Line("TOTALE", null);
        var v1 = s.Line("10,00", null);
        s.Money(v1, "10,00");
        var v2 = s.Line("1,00-", null);
        var d = s.Money(v2, "1,00-");
        var v3 = s.Line("9,00", null);
        s.Money(v3, "9,00");
        var value = s.Run([new("Total", [tl], null)], Ev("Item", [a], aa), Ev("Discount", [disc, v2], d));

        Assert.NotEqual("10.00", value.Document.Total);
        Assert.DoesNotContain(ReceiptExtractionWarnings.TotalFromAdjacentRow, value.Warnings);
        Assert.Contains(value.Anomalies!, anomaly => anomaly is { Code: ReceiptAnomalyCodes.DroppedField, EventKind: "Total" });
        NoVerifiedLine(value);
    }

    [Fact]
    public void A_total_recovered_from_the_adjacent_row_never_leaves_a_line_verified()
    {
        var s = new Sheet();
        var a = s.Article("ARTICOLO ALFA", "4,00", Row(0));
        var label = s.Line("TOTALE", null);
        var amount = s.Line("4,00", null);
        s.Money(amount, "4,00");
        var value = s.Run([new("Total", [label], null)], Ev("Item", [a.Description, a.Price], a.Amount));

        Assert.Equal("4.00", value.Document.Total);
        Assert.Contains(ReceiptExtractionWarnings.TotalFromAdjacentRow, value.Warnings);
        Assert.Equal(Unverified, Assert.Single(value.Lines).AmountAssociation);
    }

    // ---- m1: the persisted association fails closed once the evidence is EV ---------------------------------------------------------

    [Theory]
    [InlineData(null, false, LineAmountAssociation.NotAssessed)]
    [InlineData("NotAssessed", false, LineAmountAssociation.NotAssessed)]
    [InlineData(null, true, LineAmountAssociation.Unverified)]
    [InlineData("NotAssessed", true, LineAmountAssociation.Unverified)]
    [InlineData("Verified", true, LineAmountAssociation.Verified)]
    [InlineData("Conflict", true, LineAmountAssociation.Conflict)]
    [InlineData("Unverified", false, LineAmountAssociation.Unverified)]
    [InlineData("bogus", true, LineAmountAssociation.Unverified)]
    public void An_unassessed_line_of_an_assessed_segment_is_never_trusted(string? claim, bool assessed, LineAmountAssociation expected)
        => Assert.Equal(expected, ReceiptExtractionMapper.AssociationOf(claim, assessed));

    [Fact]
    public void The_assembler_records_the_spatial_rule_once_per_segment_and_the_checkpoint_keeps_it()
    {
        var s = new Sheet();
        var a = s.Article("ARTICOLO ALFA", "2,50", Row(0));
        var wire = s.Run([], Ev("Item", [a.Description, a.Price], a.Amount));
        Assert.Equal(ReceiptSpatialRules.Version, wire.SpatialRule);
        Assert.Equal("spatial-v2", ReceiptExtractionWireMapper.ToCheckpoint(wire).SpatialRule);
    }

    // ---- 10: Assemble -> checkpoint -> persisted association -> eligibility, without a database ------------------------------------

    private static PriceSourceDecision Eligibility(AiReceiptExtraction checkpoint, AiReceiptLine line) => PricePublicationPolicy.Decide(new PriceSourceFacts
    {
        ReceiptActive = true, RevisionCurrent = true, Reconciled = true, LineKind = PriceLineKind.Product,
        ProductId = Guid.NewGuid(), ProductVerified = true, StoreId = Guid.NewGuid(), StoreVerified = true,
        FormatId = Guid.NewGuid(), FormatVerified = true, Format = new FormatFact(400m, "g", null, null, null, null), Currency = "EUR",
        Quantity = 1m, QuantityKnown = true, SaleUnit = "piece", PrintedUnitPrice = decimal.Parse(line.LineAmount!, CultureInfo.InvariantCulture),
        NetAmount = decimal.Parse(line.LineAmount!, CultureInfo.InvariantCulture), Authorized = true, AmountAssociation = ReceiptExtractionMapper.AssociationOf(line.AmountAssociation, checkpoint.SpatialRule is not null),
        // eligibility-v2 as such: the ADR-36 addendum suspension (deploy default) is covered by PricePublicationPolicyTests.
        ExtractedAmountsTrusted = true
    });

    [Fact]
    public void A_misassociated_line_is_not_eligible_for_the_market_and_a_verified_one_is_even_when_the_total_reconciles()
    {
        // ALFA is printed beside its price; BETA's description cites the price stacked beside the uncited GAMMA row; the total
        // reconciles with both amounts.
        var s = new Sheet();
        var a = s.Article("ARTICOLO ALFA", "2,50", Row(0));
        var beta = s.Line("ARTICOLO BETA", Row(1));
        s.Line("ARTICOLO GAMMA", Row(2));
        var gammaPrice = s.Line("1,20", Row(2), PriceColumn);
        var gammaAmount = s.Money(gammaPrice, "1,20");
        var total = s.Article("TOTALE", "3,70", Row(4));
        var wire = s.Run([new("Total", [total.Description, total.Price], total.Amount)],
            Ev("Item", [a.Description, a.Price], a.Amount), Ev("Item", [beta, gammaPrice], gammaAmount));
        var checkpoint = ReceiptExtractionWireMapper.ToCheckpoint(wire);

        Assert.Equal(2, checkpoint.Lines.Count);
        var published = Eligibility(checkpoint, checkpoint.Lines[0]);
        Assert.Equal(PriceSourceOutcome.Published, published.Outcome);
        var held = Eligibility(checkpoint, checkpoint.Lines[1]);
        Assert.Equal((PriceSourceOutcome.PendingReview, PriceSourceReasons.AmountAssociationUnverified), (held.Outcome, held.Reason));

        // A checkpoint written before EV (no rule recorded, no association) keeps the history's eligibility (D4).
        var legacy = checkpoint with { SpatialRule = null, Lines = [checkpoint.Lines[0] with { AmountAssociation = null }] };
        Assert.Equal(LineAmountAssociation.NotAssessed,
            ReceiptExtractionMapper.AssociationOf(legacy.Lines[0].AmountAssociation, legacy.SpatialRule is not null));
        // The same line in an EV checkpoint without its association: fail closed.
        var stripped = checkpoint with { Lines = [checkpoint.Lines[0] with { AmountAssociation = null }] };
        Assert.Equal(PriceSourceOutcome.PendingReview, Eligibility(stripped, stripped.Lines[0]).Outcome);
    }

    // ---- addendum B: two tenders summing to the total ----------------------------------------------------------------------------

    [Fact]
    public void Two_cited_tenders_summing_to_the_total_leave_no_uncovered_amount()
    {
        var s = new Sheet();
        var a = s.Article("ARTICOLO ALFA", "25,00", Row(0));
        var total = s.Article("TOTALE", "25,00", Row(2));
        var voucher = s.Article("TICKET RESTAURANT", "10,00", Row(3));
        var cash = s.Article("CONTANTI", "15,00", Row(4));
        var facts = new AiReceiptFactRef[] { new("Total", [total.Description, total.Price], total.Amount) };

        // Voucher as an applied payment, cash as the tender.
        var applied = s.Run(facts, Ev("Item", [a.Description, a.Price], a.Amount),
            Ev("AppliedPayment", [voucher.Description, voucher.Price], voucher.Amount, "Voucher"), Ev("Tendered", [cash.Description, cash.Price], cash.Amount));
        Assert.Empty(applied.Anomalies!);
        Assert.Equal(["10.00", "15.00"], applied.Payments.Select(payment => payment.Amount).Order());

        // Both read as tenders: the one labelled as a voucher is that payment applied in full, not a second cash tender.
        var tenders = s.Run(facts, Ev("Item", [a.Description, a.Price], a.Amount),
            Ev("Tendered", [voucher.Description, voucher.Price], voucher.Amount), Ev("Tendered", [cash.Description, cash.Price], cash.Amount));
        Assert.Empty(tenders.Anomalies!);
        Assert.Equal(["10.00", "15.00"], tenders.Payments.Select(payment => payment.Amount).Order());
        Assert.False(tenders.Coverage.Incomplete);

        // Labels cited alone, amounts in separate boxes on the same row with realistic detection noise: recovered, not uncovered.
        var noisy = new Sheet();
        var item = noisy.Article("ARTICOLO ALFA", "25,00", Row(0));
        var totalRow = noisy.Article("TOTALE", "25,00", Row(2));
        var ticketLabel = noisy.Line("TICKET RESTAURANT", Row(3), height: .021m);
        var ticketPrice = noisy.Line("10,00", Row(3) + .002m, PriceColumn, height: .019m);
        noisy.Money(ticketPrice, "10,00");
        var cashLabel = noisy.Line("CONTANTI", Row(4), height: .02m);
        var cashPrice = noisy.Line("15,00", Row(4) - .002m, PriceColumn, height: .022m);
        noisy.Money(cashPrice, "15,00");
        var recovered = noisy.Run([new("Total", [totalRow.Description, totalRow.Price], totalRow.Amount)],
            Ev("Item", [item.Description, item.Price], item.Amount), Ev("AppliedPayment", [ticketLabel], null, "Voucher"), Ev("Tendered", [cashLabel], null));
        Assert.Empty(recovered.Anomalies!);
        Assert.Equal(["10.00", "15.00"], recovered.Payments.Select(payment => payment.Amount).Order());

        // A tender amount nothing cites is still reported: the anomaly is right there.
        var uncited = s.Run(facts, Ev("Item", [a.Description, a.Price], a.Amount), Ev("Tendered", [cash.Description, cash.Price], cash.Amount));
        Assert.Contains(uncited.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.UncoveredAmount && anomaly.AmountText == "10,00");
    }
}

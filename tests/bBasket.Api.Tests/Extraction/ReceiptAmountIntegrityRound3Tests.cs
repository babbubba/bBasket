using System.Globalization;
using bBasket.Domain.Receipts;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using Xunit;
using Sheet = bBasket.Api.Tests.Extraction.ReceiptAmountIntegrityTests.Sheet;

namespace bBasket.Api.Tests.Extraction;

/// <summary>
/// EVR1 round 3 (live replay false positive, reproduced with synthetic rows only): a document fact or payment printed as a label
/// box and an amount box on one visual row, cited by the amount box alone. Plan requirement 6: the label is adopted when it is the
/// only uncited text surely on the row (Verified, warning LabelFromVisualRow); never dropped otherwise. Purchase rows keep the
/// round-2 rule (an amount-only box beside an uncited description is a Conflict).
/// </summary>
public sealed class ReceiptAmountIntegrityRound3Tests
{
    private const decimal LabelX = .19m;
    private const decimal AmountX = .53m;

    private static decimal Row(int index) => .10m + .05m * index;

    private static AiReceiptEventRef Ev(string kind, string[] refs, string? amount, string? method = null)
        => new(kind, refs, amount, null, null, null, method);

    /// <summary>Two articles on full rows (7,34 + 5,00) and the footer row at row 3: label and amount in separate boxes.</summary>
    private static (Sheet Sheet, AiReceiptEventRef[] Items, string Label, string Amount, string Token) Footer(string quality, string label = "TOTALE COMPLESSIVO")
    {
        var s = new Sheet();
        var a = s.Article("ARTICOLO ALFA", "7,34", Row(0), quality);
        var b = s.Article("ARTICOLO BETA", "5,00", Row(1), quality);
        var labelBox = s.Line(label, Row(3), LabelX, quality);
        var amountBox = s.Line("12,34", Row(3), AmountX, quality);
        var token = s.Money(amountBox, "12,34");
        return (s, [Ev("Item", [a.Description, a.Price], a.Amount), Ev("Item", [b.Description, b.Price], b.Amount)], labelBox, amountBox, token);
    }

    private static LedgerStatus Ledger(AiReceiptWireExtraction wire)
    {
        var fragments = wire.Fragments.ToDictionary(fragment => fragment.FragmentId, _ => Guid.NewGuid(), StringComparer.Ordinal);
        var lines = new List<LedgerLine>();
        var components = new List<LedgerComponent>();
        foreach (var line in wire.Lines)
        {
            var id = Guid.NewGuid();
            var amount = line.LineAmount is null ? (decimal?)null : decimal.Parse(line.LineAmount, CultureInfo.InvariantCulture);
            lines.Add(new LedgerLine(id, LedgerLineKind.Product, null, null, amount));
            components.Add(new LedgerComponent(Guid.NewGuid(), $"line-{line.Sequence}", fragments[line.FragmentIds[0]], LedgerComponentKind.Base,
                amount is null ? LedgerInclusion.Unknown : LedgerInclusion.Counted, amount, id));
        }
        var declared = wire.Document.Total is null ? (decimal?)null : decimal.Parse(wire.Document.Total, CultureInfo.InvariantCulture);
        var payments = wire.Payments.Select(payment => new LedgerPayment(decimal.Parse(payment.Amount!, CultureInfo.InvariantCulture))).ToArray();
        return ReceiptLedger.Evaluate(new ReceiptLedgerInput(new DateOnly(2026, 6, 1), "EUR", declared,
            fragments.Values.Select(id => new LedgerFragment(id, LedgerFragmentKind.Economic)).ToArray(), lines, components, payments,
            !wire.Coverage.Incomplete && (wire.Anomalies?.Count ?? 0) == 0, false, true)).Status;
    }

    [Fact]
    public void A_total_cited_by_its_amount_box_alone_adopts_the_only_label_on_its_row_when_the_payments_after_it_pay_it()
    {
        var (s, items, _, amount, token) = Footer("Refined");
        var paidLabel = s.Line("CARTA DI CREDITO", Row(4), LabelX, "Refined");
        var paid = s.Line("12,34", Row(4), AmountX, "Refined");
        var paidToken = s.Money(paid, "12,34");
        var value = s.Run([new("Total", [amount], token)], [.. items, Ev("AppliedPayment", [paidLabel, paid], paidToken, "Card")]);

        Assert.Equal("12.34", value.Document.Total);
        Assert.Contains(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
        Assert.DoesNotContain(ReceiptExtractionWarnings.AmountAssociationUnverified, value.Warnings);
        Assert.DoesNotContain(ReceiptExtractionWarnings.UncitedTextOnAmountRow, value.Warnings);
        Assert.Empty(value.Anomalies!);
        Assert.False(value.Coverage.Incomplete);
        Assert.DoesNotContain("MissingFact:Total", value.Warnings);
        Assert.Equal(LedgerStatus.Reconciled, Ledger(value));
    }

    [Fact]
    public void A_total_cited_by_its_amount_box_alone_with_no_payment_confirming_it_is_kept_unverified_and_its_row_reported()
    {
        // EVR3 (risk B): without cited payments printed after it that pay it, the label is not adopted (the amount box may be the
        // last article's): the total is kept, Unverified, and the label row is reported, so the receipt goes to review.
        var (s, items, label, amount, token) = Footer("Refined");
        var value = s.Run([new("Total", [amount], token)], items);

        Assert.Equal("12.34", value.Document.Total);
        Assert.DoesNotContain(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
        Assert.Contains(ReceiptExtractionWarnings.AmountAssociationUnverified, value.Warnings);
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Reason == ReceiptAnomalyReasons.UncitedTextOnAmountRow && anomaly.FragmentIds.Contains(label));
        Assert.True(value.Coverage.Incomplete);
        Assert.NotEqual(LedgerStatus.Reconciled, Ledger(value));
    }

    [Fact]
    public void A_payment_cited_by_its_amount_box_alone_adopts_the_only_label_on_its_row()
    {
        var (s, items, _, _, _) = Footer("Refined");
        var total = s.Article("TOTALE", "12,34", Row(2), "Refined");
        s.Line("CARTA DI CREDITO", Row(4), LabelX, "Refined");
        var paid = s.Line("12,34", Row(4), AmountX, "Refined");
        var paidToken = s.Money(paid, "12,34");
        var value = s.Run([new("Total", [total.Description, total.Price], total.Amount)],
            [.. items, Ev("AppliedPayment", [paid], paidToken, "Card")]);

        var payment = Assert.Single(value.Payments);
        Assert.Equal("12.34", payment.Amount);
        Assert.Contains(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
        // The footer row of Footer() (label + 12,34 uncited) is a separate, unrelated matter: only the payment row is checked here.
        Assert.DoesNotContain(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.AmountAssociationConflict);
    }

    [Fact]
    public void Two_uncited_texts_on_the_total_row_keep_the_total_unverified_and_report_the_row()
    {
        var (s, items, label, amount, token) = Footer("Refined");
        var second = s.Line("EURO", Row(3), .40m, "Refined", .02m);
        var value = s.Run([new("Total", [amount], token)], items);

        Assert.Equal("12.34", value.Document.Total);
        Assert.Contains(ReceiptExtractionWarnings.AmountAssociationUnverified, value.Warnings);
        Assert.DoesNotContain(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
        var reported = value.Anomalies!.Where(anomaly => anomaly.Reason == ReceiptAnomalyReasons.UncitedTextOnAmountRow)
            .SelectMany(anomaly => anomaly.FragmentIds).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { label, second }.Order(StringComparer.Ordinal), reported);
        Assert.DoesNotContain(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.AmountAssociationConflict);
    }

    [Fact]
    public void A_total_amount_box_on_a_row_another_claim_cites_is_a_conflict()
    {
        var s = new Sheet();
        var a = s.Article("ARTICOLO ALFA", "7,34", Row(0), "Refined");
        var other = s.Line("ARTICOLO GAMMA 5,00", Row(3), LabelX, "Refined");
        var otherAmount = s.Money(other, "5,00");
        var amountBox = s.Line("12,34", Row(3), AmountX, "Refined");
        var token = s.Money(amountBox, "12,34");
        var value = s.Run([new("Total", [amountBox], token)], Ev("Item", [a.Description, a.Price], a.Amount), Ev("Item", [other], otherAmount));

        Assert.Null(value.Document.Total);
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.AmountAssociationConflict &&
            anomaly.Reason == ReceiptSpatialRules.AmountOnForeignRow && anomaly.FragmentIds.Contains(amountBox));
        Assert.DoesNotContain(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
    }

    [Fact]
    public void An_amount_only_item_box_beside_an_uncited_description_is_still_a_conflict()
    {
        var s = new Sheet();
        s.Line("ARTICOLO ALFA", Row(0), LabelX, "Refined");
        var price = s.Line("7,34", Row(0), AmountX, "Refined");
        var amount = s.Money(price, "7,34");
        var total = s.Article("TOTALE", "7,34", Row(2), "Refined");
        var value = s.Run([new("Total", [total.Description, total.Price], total.Amount)], Ev("Item", [price], amount));

        Assert.Null(Assert.Single(value.Lines).LineAmount);
        Assert.Equal(nameof(AiAmountAssociation.Conflict), value.Lines[0].AmountAssociation);
        Assert.DoesNotContain(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void With_estimated_boxes_the_total_is_kept_unverified_and_never_dropped(int uncitedTexts)
    {
        var (s, items, _, amount, token) = Footer("Estimated");
        if (uncitedTexts == 2) s.Line("EURO", Row(3), .40m, "Estimated");
        var value = s.Run([new("Total", [amount], token)], items);

        Assert.Equal("12.34", value.Document.Total);
        Assert.Contains(ReceiptExtractionWarnings.AmountAssociationUnverified, value.Warnings);
        Assert.DoesNotContain(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
        Assert.DoesNotContain(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.AmountAssociationConflict);
        Assert.DoesNotContain("MissingFact:Total", value.Warnings);
    }
}

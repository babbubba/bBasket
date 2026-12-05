using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using Xunit;
using Sheet = bBasket.Api.Tests.Extraction.ReceiptAmountIntegrityTests.Sheet;

namespace bBasket.Api.Tests.Extraction;

/// <summary>
/// EVR1 round 4 (review of the round-3 label adoption, synthetic rows only). m1: the label adopted by a tender, change or payment
/// cited by its amount box alone is part of its rows before any payment rule reads them (change, tender read as a voucher, method
/// from the label). m2: a label is adopted only when the amount is printed after the purchase rows (and a payment after the
/// total, with no uncited amount between a total and its payments): an article's description is never taken as a label.
/// </summary>
public sealed class ReceiptAmountIntegrityRound4Tests
{
    private const decimal LabelX = .19m;
    private const decimal AmountX = .53m;

    private static decimal Row(int index) => .10m + .05m * index;

    private static AiReceiptEventRef Ev(string kind, string[] refs, string? amount, string? method = null)
        => new(kind, refs, amount, null, null, null, method);

    /// <summary>A label box and an amount box on the same visual row (Detected).</summary>
    private static (string Label, string Amount, string Token) Split(Sheet sheet, string label, string amount, int row)
    {
        var labelBox = sheet.Line(label, Row(row), LabelX);
        var amountBox = sheet.Line(amount, Row(row), AmountX);
        return (labelBox, amountBox, sheet.Money(amountBox, amount));
    }

    [Fact]
    public void Tender_and_change_cited_by_their_amount_boxes_alone_settle_the_cash_paid()
    {
        var s = new Sheet();
        var item = Split(s, "ARTICOLO ALFA", "12,34", 0);
        var total = Split(s, "TOTALE COMPLESSIVO", "12,34", 2);
        var cash = Split(s, "CONTANTI", "20,00", 3);
        var change = Split(s, "RESTO", "7,66", 4);
        var value = s.Run([new("Total", [total.Label, total.Amount], total.Token)], Ev("Item", [item.Label, item.Amount], item.Token),
            Ev("Tendered", [cash.Amount], cash.Token), Ev("Change", [change.Amount], change.Token));

        var payment = Assert.Single(value.Payments);
        Assert.Equal(("Cash", "12.34", "20.00", "7.66"), (payment.Method, payment.Amount, payment.Tendered, payment.Change));
        Assert.Contains(cash.Label, payment.FragmentIds);
        Assert.Contains(change.Label, payment.FragmentIds);
        Assert.Contains(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
        Assert.DoesNotContain("PaymentSummaryNotCounted", value.Warnings);
        Assert.Empty(value.Anomalies!);
        Assert.False(value.Coverage.Incomplete);
    }

    [Fact]
    public void Tender_and_change_with_their_labels_cited_settle_the_same_cash_paid()
    {
        var s = new Sheet();
        var item = Split(s, "ARTICOLO ALFA", "12,34", 0);
        var total = Split(s, "TOTALE COMPLESSIVO", "12,34", 2);
        var cash = Split(s, "CONTANTI", "20,00", 3);
        var change = Split(s, "RESTO", "7,66", 4);
        var value = s.Run([new("Total", [total.Label, total.Amount], total.Token)], Ev("Item", [item.Label, item.Amount], item.Token),
            Ev("Tendered", [cash.Label, cash.Amount], cash.Token), Ev("Change", [change.Label, change.Amount], change.Token));

        Assert.Equal("12.34", Assert.Single(value.Payments).Amount);
        Assert.DoesNotContain(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
        Assert.Empty(value.Anomalies!);
    }

    [Fact]
    public void A_voucher_tender_cited_by_its_amount_box_alone_is_applied_and_the_cash_tender_is_kept()
    {
        var s = new Sheet();
        var item = Split(s, "ARTICOLO ALFA", "30,00", 0);
        var total = Split(s, "TOTALE", "30,00", 2);
        var ticket = Split(s, "TICKET RESTAURANT", "8,00", 3);
        var cash = Split(s, "CONTANTI", "22,00", 4);
        var value = s.Run([new("Total", [total.Label, total.Amount], total.Token)], Ev("Item", [item.Label, item.Amount], item.Token),
            Ev("Tendered", [ticket.Amount], ticket.Token), Ev("Tendered", [cash.Label, cash.Amount], cash.Token));

        Assert.Equal(new[] { ("Cash", "22.00"), ("Voucher", "8.00") },
            value.Payments.Select(payment => (payment.Method, payment.Amount!)).Order());
        Assert.Contains("TenderReadAsPayment", value.Warnings);
        Assert.DoesNotContain(value.Anomalies!, anomaly => anomaly.Reason == "DuplicateEvent");
        Assert.Empty(value.Anomalies!);
    }

    [Fact]
    public void The_method_of_a_payment_cited_by_its_amount_box_alone_is_read_from_the_adopted_label()
    {
        var s = new Sheet();
        var item = Split(s, "ARTICOLO ALFA", "9,10", 0);
        var total = Split(s, "TOTALE", "9,10", 2);
        var paid = Split(s, "PAGAMENTO BANCOMAT", "9,10", 3);
        var value = s.Run([new("Total", [total.Label, total.Amount], total.Token)], Ev("Item", [item.Label, item.Amount], item.Token),
            Ev("AppliedPayment", [paid.Amount], paid.Token, "Unknown"));

        var payment = Assert.Single(value.Payments);
        Assert.Equal(("Card", "9.10"), (payment.Method, payment.Amount));
        Assert.Contains("PaymentMethodFromLabel", value.Warnings);
        Assert.Contains(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
    }

    [Fact]
    public void An_article_amount_box_cited_as_a_payment_never_adopts_the_article_description()
    {
        var s = new Sheet();
        var a = Split(s, "ARTICOLO ALFA", "7,34", 0);
        var b = Split(s, "ARTICOLO BETA", "5,00", 1);
        var total = Split(s, "TOTALE", "12,34", 3);
        var value = s.Run([new("Total", [total.Label, total.Amount], total.Token)], Ev("Item", [a.Label, a.Amount], a.Token),
            Ev("AppliedPayment", [b.Amount], b.Token, "Card"));

        Assert.DoesNotContain(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Reason == ReceiptAnomalyReasons.UncitedTextOnAmountRow && anomaly.FragmentIds.Contains(b.Label));
        Assert.DoesNotContain(value.Payments, payment => payment.FragmentIds.Contains(b.Label));
        Assert.Contains(ReceiptExtractionWarnings.AmountAssociationUnverified, value.Warnings);
        Assert.True(value.Coverage.Incomplete);
    }

    [Fact]
    public void An_article_amount_box_cited_as_the_total_never_adopts_the_article_description()
    {
        var s = new Sheet();
        var a = Split(s, "ARTICOLO ALFA", "7,34", 0);
        var b = Split(s, "ARTICOLO BETA", "5,00", 1);
        Split(s, "TOTALE", "12,34", 3);
        var paid = Split(s, "CARTA", "12,34", 4);
        var value = s.Run([new("Total", [b.Amount], b.Token)], Ev("Item", [a.Label, a.Amount], a.Token),
            Ev("AppliedPayment", [paid.Label, paid.Amount], paid.Token, "Card"));

        Assert.DoesNotContain(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Reason == ReceiptAnomalyReasons.UncitedTextOnAmountRow && anomaly.FragmentIds.Contains(b.Label));
        Assert.True(value.Coverage.Incomplete);
    }

    [Fact]
    public void A_footer_total_and_tenders_after_the_articles_cited_by_their_amount_boxes_alone_adopt_their_labels()
    {
        var s = new Sheet();
        var a = Split(s, "ARTICOLO ALFA", "7,34", 0);
        var b = Split(s, "ARTICOLO BETA", "5,00", 1);
        var total = Split(s, "TOTALE COMPLESSIVO", "12,34", 3);
        var cash = Split(s, "CONTANTI", "50,00", 4);
        var change = Split(s, "RESTO", "37,66", 5);
        var value = s.Run([new("Total", [total.Amount], total.Token)], Ev("Item", [a.Label, a.Amount], a.Token),
            Ev("Item", [b.Label, b.Amount], b.Token), Ev("Tendered", [cash.Amount], cash.Token), Ev("Change", [change.Amount], change.Token));

        Assert.Equal("12.34", value.Document.Total);
        var payment = Assert.Single(value.Payments);
        Assert.Equal(("Cash", "12.34"), (payment.Method, payment.Amount));
        Assert.Contains(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
        Assert.DoesNotContain(ReceiptExtractionWarnings.AmountAssociationUnverified, value.Warnings);
        Assert.Empty(value.Anomalies!);
        Assert.False(value.Coverage.Incomplete);
    }

    [Fact]
    public void A_text_of_another_claim_uncertainly_on_the_total_row_prevents_the_adoption()
    {
        var s = new Sheet();
        var a = Split(s, "ARTICOLO ALFA", "12,34", 0);
        var note = s.Line("NOTA ARTICOLO", Row(2) + .009m, .8m);
        var total = Split(s, "TOTALE", "12,34", 2);
        var value = s.Run([new("Total", [total.Amount], total.Token)], Ev("Item", [a.Label, a.Amount], a.Token), Ev("Item", [note], null));

        Assert.DoesNotContain(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
        Assert.Equal("12.34", value.Document.Total);
    }
}

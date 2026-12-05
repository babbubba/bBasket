using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using Xunit;
using Sheet = bBasket.Api.Tests.Extraction.ReceiptAmountIntegrityTests.Sheet;

namespace bBasket.Api.Tests.Extraction;

/// <summary>
/// EVR3 (client decisions on the two residual risks of ADR-36, synthetic rows only).
/// A: a stacked amount (not printed on the row of the claim's first row) whose own visual row opens with a description of its own
/// (letters before its first number) may belong to a second article: at most Unverified. Detail rows (numbers first) stay Verified.
/// B: a total or payment label adopted from the visual row (not cited by the answer) is confirmed only by the payments cited after
/// the total paying exactly that total; otherwise nothing is adopted, the amount is kept Unverified and the row is reported, so an
/// article read as the total or as a payment never reconciles silently.
/// </summary>
public sealed class ReceiptResidualRiskTests
{
    private const string Verified = nameof(AiAmountAssociation.Verified);
    private const decimal Price = .7m;
    private const decimal LabelX = .19m;
    private const decimal AmountX = .53m;

    private static decimal Row(int index) => .10m + .05m * index;

    private static AiReceiptEventRef Ev(string kind, string[] refs, string? amount, string? quantity = null, string? unitPrice = null,
        string? method = null)
        => new(kind, refs, amount, quantity, unitPrice, null, method);

    private static AiReceiptFactRef Total((string Description, string Price, string Amount) total)
        => new("Total", [total.Description, total.Price], total.Amount);

    private static (string Label, string Amount, string Token) Split(Sheet sheet, string label, string amount, int row)
    {
        var labelBox = sheet.Line(label, Row(row), LabelX);
        var amountBox = sheet.Line(amount, Row(row), AmountX);
        return (labelBox, amountBox, sheet.Money(amountBox, amount));
    }

    // ---- Risk A ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void An_amount_reached_through_the_next_articles_full_row_with_quantity_and_unit_price_is_not_verified()
    {
        var s = new Sheet();
        var first = s.Line("ARTICOLO ALFA", Row(0));
        var next = s.Line("ARTICOLO BETA 2 x 1,73 3,46", Row(1));
        var quantity = s.Token(next, "2", "integer", 2m);
        var unitPrice = s.Money(next, "1,73");
        var amount = s.Money(next, "3,46");
        var total = s.Article("TOTALE", "3,46", Row(3));
        var value = s.Run([Total(total)], Ev("Item", [first], amount, quantity, unitPrice));

        var line = Assert.Single(value.Lines);
        Assert.Contains(next, line.FragmentIds);
        Assert.Equal("3.46", line.LineAmount);
        Assert.NotEqual(Verified, line.AmountAssociation);
    }

    [Fact]
    public void A_weighed_detail_row_with_refined_boxes_under_its_description_stays_verified()
    {
        var s = new Sheet();
        var description = s.Line("FORMAGGIO DI PROVA", Row(0), quality: "Refined");
        var detail = s.Line("0,350 kg x 12,00 EUR/kg", Row(1), quality: "Refined");
        var quantity = s.Token(detail, "0,350", "decimal", .350m);
        var unitPrice = s.Money(detail, "12,00");
        s.Token(detail, "EUR", "currency", null);
        var price = s.Line("4,20", Row(1), Price, "Refined");
        var amount = s.Money(price, "4,20");
        var total = s.Article("TOTALE", "4,20", Row(3), "Refined");
        var value = s.Run([Total(total)], Ev("Item", [description, detail, price], amount, quantity, unitPrice));

        Assert.Equal(Verified, Assert.Single(value.Lines).AmountAssociation);
        Assert.Empty(value.Anomalies!);
    }

    [Fact]
    public void A_counted_detail_row_in_one_box_under_its_description_stays_verified()
    {
        var s = new Sheet();
        var description = s.Line("SALUME DEMO", Row(0), quality: "Refined");
        var detail = s.Line("2 x 2,10 4,20", Row(1), quality: "Refined");
        var quantity = s.Token(detail, "2", "integer", 2m);
        var unitPrice = s.Money(detail, "2,10");
        var amount = s.Money(detail, "4,20");
        var total = s.Article("TOTALE", "4,20", Row(3), "Refined");
        var value = s.Run([Total(total)], Ev("Item", [description, detail], amount, quantity, unitPrice));

        Assert.Equal(Verified, Assert.Single(value.Lines).AmountAssociation);
        Assert.Empty(value.Anomalies!);
    }

    // ---- Risk B ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_last_article_amount_box_cited_as_the_total_of_a_cropped_receipt_is_reported_and_never_reconciles()
    {
        var s = new Sheet();
        var a = Split(s, "ARTICOLO ALFA", "6,10", 0);
        var b = Split(s, "ARTICOLO BETA", "6,10", 1);
        var value = s.Run([new("Total", [b.Amount], b.Token)], Ev("Item", [a.Label, a.Amount], a.Token));

        Assert.Equal("6.10", value.Document.Total);
        Assert.DoesNotContain(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Reason == ReceiptAnomalyReasons.UncitedTextOnAmountRow && anomaly.FragmentIds.Contains(b.Label));
        Assert.True(value.Coverage.Incomplete);
    }

    [Fact]
    public void An_article_amount_box_cited_as_a_payment_without_a_cited_total_is_reported()
    {
        var s = new Sheet();
        var a = Split(s, "ARTICOLO ALFA", "6,10", 0);
        var b = Split(s, "ARTICOLO BETA", "2,40", 1);
        Split(s, "TOTALE", "8,50", 3);
        var value = s.Run([], Ev("Item", [a.Label, a.Amount], a.Token), Ev("AppliedPayment", [b.Amount], b.Token, method: "Card"));

        Assert.DoesNotContain(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Reason == ReceiptAnomalyReasons.UncitedTextOnAmountRow && anomaly.FragmentIds.Contains(b.Label));
        Assert.True(value.Coverage.Incomplete);
    }

    [Fact]
    public void A_subtotal_amount_box_cited_as_the_total_without_payments_is_reported()
    {
        var s = new Sheet();
        var a = Split(s, "ARTICOLO ALFA", "6,10", 0);
        var b = Split(s, "ARTICOLO BETA", "2,40", 1);
        var subtotal = Split(s, "SUBTOTALE", "8,50", 2);
        Split(s, "SCONTO", "0,50-", 3);
        Split(s, "TOTALE", "8,00", 4);
        var value = s.Run([new("Total", [subtotal.Amount], subtotal.Token)],
            Ev("Item", [a.Label, a.Amount], a.Token), Ev("Item", [b.Label, b.Amount], b.Token));

        Assert.DoesNotContain(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
        Assert.True(value.Coverage.Incomplete);
    }
}

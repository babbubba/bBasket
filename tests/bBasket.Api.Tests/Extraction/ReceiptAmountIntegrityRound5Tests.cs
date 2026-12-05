using System.Globalization;
using bBasket.Domain.Receipts;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using Xunit;
using Sheet = bBasket.Api.Tests.Extraction.ReceiptAmountIntegrityTests.Sheet;

namespace bBasket.Api.Tests.Extraction;

/// <summary>
/// EVR1 round 5 (offline replay regression of round 4, reproduced with synthetic rows only): a footer whose total is cited by its
/// amount box alone and is followed, before the payments, by a payment summary row nothing cites. The uncited amount no longer
/// blocks the label when the total is confirmed twice by what the answer cites: it equals its purchase lines and adjustments and,
/// when payments are cited, what they pay. An article's amount box cited as the total (round 4, m2) still never adopts.
/// </summary>
public sealed class ReceiptAmountIntegrityRound5Tests
{
    private const decimal LabelX = .19m;
    private const decimal AmountX = .53m;

    private static decimal Row(int index) => .10m + .05m * index;

    private static AiReceiptEventRef Ev(string kind, string[] refs, string? amount, string? method = null)
        => new(kind, refs, amount, null, null, null, method);

    private static (string Label, string Amount, string Token) Split(Sheet sheet, string label, string amount, int row)
    {
        var labelBox = sheet.Line(label, Row(row), LabelX, "Refined");
        var amountBox = sheet.Line(amount, Row(row), AmountX, "Refined");
        return (labelBox, amountBox, sheet.Money(amountBox, amount));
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
    public void A_total_followed_by_an_uncited_payment_summary_row_adopts_its_label_when_lines_and_payments_confirm_it()
    {
        var s = new Sheet();
        var a = Split(s, "ARTICOLO ALFA", "7,34", 0);
        var b = Split(s, "ARTICOLO BETA", "5,00", 1);
        var total = Split(s, "TOTALE COMPLESSIVO", "12,34", 3);
        var vat = Split(s, "DI CUI IVA", "1,11", 4);
        Split(s, "PAGAMENTO ELETTRONICO", "4,34", 5);
        var voucher = Split(s, "BUONI PASTO", "8,00", 6);
        s.Line("DETTAGLIO PAGAMENTI", Row(8), LabelX, "Refined");
        var card = Split(s, "CARTA DI CREDITO", "4,34", 9);
        var value = s.Run([new("Total", [total.Amount], total.Token)],
            Ev("Item", [a.Label, a.Amount], a.Token), Ev("Item", [b.Label, b.Amount], b.Token), Ev("Info", [vat.Amount], vat.Token),
            Ev("AppliedPayment", [voucher.Label, voucher.Amount], voucher.Token, "Voucher"),
            Ev("AppliedPayment", [card.Label, card.Amount], card.Token, "Card"));

        Assert.Equal("12.34", value.Document.Total);
        Assert.Contains(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
        Assert.DoesNotContain(ReceiptExtractionWarnings.AmountAssociationUnverified, value.Warnings);
        Assert.Equal(new[] { ("Card", "4.34"), ("Voucher", "8.00") }, value.Payments.Select(payment => (payment.Method, payment.Amount!)).Order());
        Assert.Empty(value.Anomalies!);
        Assert.False(value.Coverage.Incomplete);
        Assert.Equal(LedgerStatus.Reconciled, Ledger(value));
        Assert.All(value.Lines, line => Assert.Equal(nameof(AiAmountAssociation.Verified), line.AmountAssociation));
    }

    [Fact]
    public void The_same_footer_with_payments_that_do_not_pay_the_total_keeps_it_unverified_and_reports_the_label()
    {
        var s = new Sheet();
        var a = Split(s, "ARTICOLO ALFA", "7,34", 0);
        var b = Split(s, "ARTICOLO BETA", "5,00", 1);
        var total = Split(s, "TOTALE COMPLESSIVO", "12,34", 3);
        Split(s, "PAGAMENTO ELETTRONICO", "4,34", 5);
        var voucher = Split(s, "BUONI PASTO", "8,00", 6);
        var value = s.Run([new("Total", [total.Amount], total.Token)],
            Ev("Item", [a.Label, a.Amount], a.Token), Ev("Item", [b.Label, b.Amount], b.Token),
            Ev("AppliedPayment", [voucher.Label, voucher.Amount], voucher.Token, "Voucher"));

        Assert.Equal("12.34", value.Document.Total);
        Assert.DoesNotContain(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Reason == ReceiptAnomalyReasons.UncitedTextOnAmountRow && anomaly.FragmentIds.Contains(total.Label));
    }

    [Fact]
    public void An_article_amount_box_cited_as_the_total_never_adopts_even_when_it_equals_the_other_cited_lines()
    {
        // The only other cited article prints the same amount: the lines alone would confirm the false total. The cited payment
        // (the real total, 10,00) does not.
        var s = new Sheet();
        var a = Split(s, "ARTICOLO ALFA", "5,00", 0);
        var b = Split(s, "ARTICOLO BETA", "5,00", 1);
        Split(s, "TOTALE", "10,00", 3);
        var paid = Split(s, "CARTA", "10,00", 4);
        var value = s.Run([new("Total", [b.Amount], b.Token)], Ev("Item", [a.Label, a.Amount], a.Token),
            Ev("AppliedPayment", [paid.Label, paid.Amount], paid.Token, "Card"));

        Assert.DoesNotContain(ReceiptExtractionWarnings.LabelFromVisualRow, value.Warnings);
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Reason == ReceiptAnomalyReasons.UncitedTextOnAmountRow && anomaly.FragmentIds.Contains(b.Label));
        Assert.True(value.Coverage.Incomplete);
    }
}

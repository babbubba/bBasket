using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// Semantic integrity of the interpretation (X2-B2): what the assembler does with the interpreter's answer. All receipts here
/// are invented; no printed text, amount or merchant comes from a real receipt.
/// </summary>
public sealed class ReceiptSemanticsTests
{
    private static readonly ReceiptSegmentGeometry Geometry = new(0, 0, 1000, 0, 1000, 1);

    private static AiLayoutLine Plain(string text) => new(text, null);

    private static AiLayoutLine Row(params string[] cells)
        => new(string.Join(' ', cells.Where(cell => cell.Length > 0)), null, AiBoxQuality.Estimated, AiLayoutRole.TableRow, cells);

    private static AiLayoutLine Head(params string[] cells)
        => new(string.Join(' ', cells.Where(cell => cell.Length > 0)), null, AiBoxQuality.Estimated, AiLayoutRole.TableHeader, cells);

    private sealed class Case(params AiLayoutLine[] lines)
    {
        public ReceiptReferenceAssembler.Evidence Evidence { get; } = ReceiptReferenceAssembler.Prepare(new AiReceiptLayout(lines, false))!;
        public string F(int index) => $"L{index + 1}";
        public string Tok(int fragment, string printed)
            => Evidence.Tokens.Values.Single(token => token.FragmentId == F(fragment) && token.Printed == printed).Id;
        public AiReceiptWireExtraction Run(AiReceiptFactRef[] facts, params AiReceiptEventRef[] events)
            => ReceiptReferenceAssembler.Assemble(Evidence, new AiReceiptReferences(facts, events), Geometry);
    }

    private static AiReceiptEventRef Item(string[] refs, string? amount) => new("Item", refs, amount, null, null, null, null);
    private static AiReceiptEventRef Note(string[] refs, string? parent) => new("Note", refs, null, null, null, null, null, parent);
    private static AiReceiptEventRef Event(string kind, string[] refs, string? amount, string? method = null)
        => new(kind, refs, amount, null, null, null, method);

    [Fact]
    public void Identical_rows_stay_separate_and_annotations_follow_their_article_by_parent_or_print_order()
    {
        var c = new Case(Plain("BANCO SINTETICO"), Head("DESCRIZIONE", "IVA", "PREZZO"),
            Row("ARTICOLO UNO", "10,0%", "1,50"), Row("Offerta generica", "", ""),
            Row("ARTICOLO UNO", "10,0%", "1,50"), Row("Offerta generica", "", ""),
            Row("ARTICOLO UNO", "10,0%", "1,50"),
            Row("ARTICOLO DUE", "22,0%", "0,10"), Row("Offerta generica", "", ""),
            Row("ARTICOLO TRE", "4,0%", "2,00"), Row("Offerta generica", "", ""),
            Plain("TOTALE 6,60"));
        var value = c.Run([new("Total", [c.F(11)], c.Tok(11, "6,60"))],
            Item([c.F(2)], c.Tok(2, "1,50")), Note([c.F(3)], c.F(2)),
            Item([c.F(4)], c.Tok(4, "1,50")), Note([c.F(5)], c.F(4)),
            Item([c.F(6)], c.Tok(6, "1,50")),
            Item([c.F(7)], c.Tok(7, "0,10")), Note([c.F(8)], null),
            Item([c.F(9)], c.Tok(9, "2,00")), Note([c.F(10)], "L99"));

        Assert.Equal(5, value.Lines.Count);
        Assert.Equal(["1.50", "1.50", "1.50", "0.10", "2.00"], value.Lines.Select(line => line.LineAmount));
        Assert.Equal(5, value.Lines.SelectMany(line => line.FragmentIds).Distinct().Count());
        Assert.Equal("L4|L6||L9|L11", string.Join('|', value.Lines.Select(line => string.Join('+', line.AnnotationFragmentIds ?? []))));
        // An annotation is not a purchase, an adjustment or an anomaly: it changes no amount.
        Assert.Empty(value.Adjustments);
        Assert.Empty(value.Anomalies!);
        Assert.DoesNotContain("AnnotationUnlinked", value.Warnings);
        Assert.Equal("6.60", value.Document.Total);

        var checkpoint = ReceiptExtractionWireMapper.ToCheckpoint(value);
        Assert.Equal("Informational", checkpoint.Fragments.Single(fragment => fragment.FragmentId == "L4").Kind);
        Assert.Equal(["L4"], checkpoint.Lines[0].AnnotationFragmentIds);
        Assert.Equal(("Detected", "Estimated"), (checkpoint.Fragments[0].BoxQuality, checkpoint.Fragments[3].BoxQuality));
    }

    [Fact]
    public void An_annotation_does_not_jump_over_a_payment_to_an_earlier_article()
    {
        var c = new Case(Row("ARTICOLO UNO", "10,0%", "1,50"), Plain("CONTANTI 1,50"), Row("Offerta generica", "", ""));
        var value = c.Run([], Item([c.F(0)], c.Tok(0, "1,50")), Event("Tendered", [c.F(1)], c.Tok(1, "1,50")), Note([c.F(2)], null));
        Assert.Null(value.Lines[0].AnnotationFragmentIds);
        Assert.Contains("AnnotationUnlinked", value.Warnings);
    }

    [Fact]
    public void One_event_citing_two_identical_fragments_loses_no_amount_silently()
    {
        var c = new Case(Row("BARRETTA", "10,0%", "1,49"), Row("BARRETTA", "10,0%", "1,49"), Plain("TOTALE 2,98"));
        var one = c.Run([new("Total", [c.F(2)], c.Tok(2, "2,98"))], Item([c.F(0), c.F(1)], c.Tok(0, "1,49")));
        Assert.Single(one.Lines);
        var anomaly = Assert.Single(one.Anomalies!);
        Assert.Equal((ReceiptAnomalyCodes.UncoveredAmount, "UnusedAmountInCitedRows", "1,49", "L2"),
            (anomaly.Code, anomaly.Reason, anomaly.AmountText, string.Join('+', anomaly.FragmentIds)));
        Assert.True(one.Coverage.Incomplete);

        // Two events, each on its own physical row: two lines, nothing reported.
        var two = c.Run([new("Total", [c.F(2)], c.Tok(2, "2,98"))], Item([c.F(0)], c.Tok(0, "1,49")), Item([c.F(1)], c.Tok(1, "1,49")));
        Assert.Equal(2, two.Lines.Count);
        Assert.Empty(two.Anomalies!);
    }

    [Fact]
    public void A_quantity_times_unit_price_row_is_not_an_unused_amount()
    {
        var c = new Case(Plain("POMODORI"), Plain("6 X 0,59"), Plain("3,54"), Plain("TOTALE 3,54"));
        var value = c.Run([new("Total", [c.F(3)], c.Tok(3, "3,54"))],
            new AiReceiptEventRef("Item", [c.F(0), c.F(1), c.F(2)], c.Tok(2, "3,54"), c.Tok(1, "6"), c.Tok(1, "0,59"), null, null));
        Assert.Empty(value.Anomalies!);
        Assert.Equal(("6", "0.59"), (value.Lines[0].Quantity, value.Lines[0].UnitPrice));
    }

    [Fact]
    public void An_annotation_row_with_an_amount_is_an_anomaly_and_never_an_annotation()
    {
        var c = new Case(Row("ARTICOLO UNO", "10,0%", "1,49"), Row("Offerte Articolo generica", "10,0%", "1,49"));
        var value = c.Run([], Item([c.F(0)], c.Tok(0, "1,49")), Note([c.F(1)], c.F(0)));
        Assert.Null(value.Lines[0].AnnotationFragmentIds);
        var anomaly = Assert.Single(value.Anomalies!);
        Assert.Equal((ReceiptAnomalyCodes.UncoveredAmount, "Note", "AmountOnAnnotationRow", "1,49"),
            (anomaly.Code, anomaly.EventKind, anomaly.Reason, anomaly.AmountText));
    }

    [Fact]
    public void A_discount_that_is_not_negative_is_an_anomaly_and_a_trailing_minus_discount_is_counted()
    {
        var c = new Case(Plain("LATTE 2,00"), Plain("SCONTO 1,00"), Plain("SCONTO 0,50-"));
        var value = c.Run([], Item([c.F(0)], c.Tok(0, "2,00")), Event("Discount", [c.F(1)], c.Tok(1, "1,00")),
            Event("Discount", [c.F(2)], c.Tok(2, "0,50-")));
        Assert.Equal("-0.50", Assert.Single(value.Adjustments).Amount);
        var anomaly = Assert.Single(value.Anomalies!);
        Assert.Equal((ReceiptAnomalyCodes.DroppedEvent, "Discount", "DiscountAmountNotNegative", "1,00"),
            (anomaly.Code, anomaly.EventKind, anomaly.Reason, anomaly.AmountText));
    }

    [Fact]
    public void Unreadable_purchase_amounts_keep_their_row_with_a_null_amount_and_a_skipped_row_is_reported()
    {
        var c = new Case(Row("COLA ZERO", "22,0%", "0,"), Row("COLA ZERO", "22,0%", "0,0"), Row("COLA ZERO", "22,0%"),
            Row("PANE", "4,0%", "1,00"), Row("TONNO", "10,0%", "1,5?"), Head("DESCRIZIONE", "IVA", "PREZZO"));
        var value = c.Run([],
            Item([c.F(0)], null), Item([c.F(1)], c.Tok(1, "0,0")), Item([c.F(2)], null), Item([c.F(3)], c.Tok(3, "1,00")));

        Assert.Equal([null, null, null, "1.00"], value.Lines.Select(line => line.LineAmount));
        Assert.Equal(4, value.Lines.Count);
        var unread = value.Anomalies!.Where(anomaly => anomaly.Code == ReceiptAnomalyCodes.UnreadAmount).ToArray();
        Assert.Equal(["MissingToken", "TokenFormNotAllowed", "MissingToken"], unread.Select(anomaly => anomaly.Reason));
        Assert.Equal([null, "0,0", null], unread.Select(anomaly => anomaly.AmountText));
        // The tuna row was never cited: reported with the unreadable price as printed; the column header never is.
        var skipped = Assert.Single(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.UncitedRow);
        Assert.Equal(("L5", "1,5"), (string.Join('+', skipped.FragmentIds), skipped.AmountText));
        Assert.Equal(4, value.Anomalies!.Count);
        Assert.True(value.Coverage.Incomplete);
        Assert.Contains("LineAmountMissing", value.Warnings);
        // No total is rebuilt: the draft stays "not read" and the ledger asks for review.
        Assert.Null(value.Document.Total);
    }

    [Fact]
    public void Rows_read_as_a_list_without_cells_are_handled_the_same_way()
    {
        // A tall image can come back as a list region: plain text rows, no cells. An uncited row with a rate and a truncated
        // price is reported; an annotation row is attached by print order.
        var c = new Case(Plain("PANE 4,0% 1,00"), Plain("Offerta generica"), Plain("COLA ZERO 22,0% 0,"), Plain("TOTALE 1,00"));
        var value = c.Run([new("Total", [c.F(3)], c.Tok(3, "1,00"))], Item([c.F(0)], c.Tok(0, "1,00")), Note([c.F(1)], null));
        Assert.Equal("L2", string.Join('+', value.Lines[0].AnnotationFragmentIds!));
        var skipped = Assert.Single(value.Anomalies!);
        Assert.Equal((ReceiptAnomalyCodes.UncitedRow, "L3", null), (skipped.Code, string.Join('+', skipped.FragmentIds), skipped.AmountText));
    }

    [Fact]
    public void A_currency_named_on_a_row_without_a_currency_token_is_a_warning_not_an_anomaly()
    {
        var c = new Case(Plain("LATTE 4,00"), Plain("TOTALE COMPLESSIVO 4,00"));
        var value = c.Run([new("Total", [c.F(1)], c.Tok(1, "4,00")), new("Currency", [c.F(1)], null)], Item([c.F(0)], c.Tok(0, "4,00")));
        Assert.Equal("4.00", value.Document.Total);
        Assert.Contains("DroppedReference", value.Warnings);
        Assert.DoesNotContain(value.Anomalies ?? [], anomaly => anomaly.Code == ReceiptAnomalyCodes.DroppedField);
    }

    [Fact]
    public void A_total_missing_from_the_transcription_stays_null_and_is_signalled_never_rebuilt_from_the_payments()
    {
        var c = new Case(Plain("BANCO SINTETICO"), Plain("03/12/2026 10:15"), Plain("LATTE 4,00"), Plain("TOTALE COMPLESSIVO"),
            Plain("Ticket 3,00"), Plain("Satispay 1,00"));
        var value = c.Run([new("Merchant", [c.F(0)], null), new("Date", [c.F(1)], c.Tok(1, "03/12/2026"))],
            Item([c.F(2)], c.Tok(2, "4,00")), Event("AppliedPayment", [c.F(4)], c.Tok(4, "3,00"), "Voucher"),
            Event("AppliedPayment", [c.F(5)], c.Tok(5, "1,00"), "Card"));
        Assert.Null(value.Document.Total);
        Assert.Contains("MissingFact:Total", value.Warnings);
        Assert.DoesNotContain("MissingFact:Date", value.Warnings);
        Assert.Equal(["Voucher", "Card"], value.Payments.Select(payment => payment.Method));

        // A total fact without its token is a dropped field with the printed row, not a guess.
        var named = c.Run([new("Total", [c.F(3)], null)], Item([c.F(2)], c.Tok(2, "4,00")));
        Assert.Null(named.Document.Total);
        Assert.Equal((ReceiptAnomalyCodes.DroppedField, "Total", "MissingToken"),
            (named.Anomalies![0].Code, named.Anomalies[0].EventKind, named.Anomalies[0].Reason));
    }

    [Fact]
    public void A_total_naming_a_payment_row_is_read_as_printed_and_left_to_the_ledger_to_contradict()
    {
        var c = new Case(Plain("LATTE 4,00"), Plain("TOTALE 4,00"), Plain("CONTANTI 5,00"));
        var value = c.Run([new("Total", [c.F(2)], c.Tok(2, "5,00"))], Item([c.F(0)], c.Tok(0, "4,00")));
        Assert.Equal("5.00", value.Document.Total);
        Assert.Equal("4.00", value.Lines[0].LineAmount);
        // The printed total row (4,00) is acknowledged by no fact or event: reported, so the contradiction is never silent.
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.UncoveredAmount && anomaly.FragmentIds.Contains("L2"));
    }

    [Fact]
    public void Banner_legal_name_and_vat_number_on_one_fragment_and_a_two_row_address_are_all_extracted()
    {
        var c = new Case(Plain("BANCO SINTETICO"), Plain("BANCO SINTETICO SRL P.I. 01234567890"), Plain("VIA SINTETICA 1"),
            Plain("10100 CITTA (TO)"));
        var value = c.Run([new("Merchant", [c.F(0)], null), new("LegalName", [c.F(1)], null),
            new("VatNumber", [c.F(1)], c.Tok(1, "01234567890")), new("Address", [c.F(2), c.F(3)], null)]);
        Assert.Equal(("BANCO SINTETICO", "BANCO SINTETICO SRL P.I. 01234567890", "01234567890", "VIA SINTETICA 1 10100 CITTA (TO)"),
            (value.Merchant.ChainName, value.Merchant.LegalName, value.Merchant.VatNumber, value.Merchant.StoreAddress));
        Assert.Equal(["L1", "L2", "L3", "L4"], value.Merchant.Evidence.Order());

        var checkpoint = ReceiptExtractionWireMapper.ToCheckpoint(value);
        Assert.Equal(2, checkpoint.Merchant.Evidence.Count(item => item.FieldPath == "merchant.storeAddress"));
        Assert.Contains(checkpoint.Merchant.Evidence, item => item.FieldPath == "merchant.vatNumber");
        Assert.Contains(checkpoint.Merchant.Evidence, item => item.FieldPath == "merchant.legalName");
    }

    [Fact]
    public void A_vat_number_fact_whose_token_is_not_a_long_integer_is_dropped()
    {
        var c = new Case(Plain("BANCO SRL P.I. 12"));
        var value = c.Run([new("VatNumber", [c.F(0)], c.Tok(0, "12"))]);
        Assert.Null(value.Merchant.VatNumber);
        Assert.Equal((ReceiptAnomalyCodes.DroppedField, "VatNumber", "InvalidPrintedValue"),
            (value.Anomalies![0].Code, value.Anomalies[0].EventKind, value.Anomalies[0].Reason));
    }

    private static Case Payments() => new(Row("ARTICOLO", "22,0%", "4,00"), Plain("TOTALE 4,00"), Plain("Ticket 3,00"),
        Plain("Satispay 1,00"), Plain("DETTAGLIO FORME DI PAGAMENTO"), Plain("Ticket 3,00"), Plain("Satispay 1,00"));

    [Fact]
    public void A_footer_payment_detail_cited_as_information_is_never_counted_twice()
    {
        var c = Payments();
        var value = c.Run([new("Total", [c.F(1)], c.Tok(1, "4,00"))], Item([c.F(0)], c.Tok(0, "4,00")),
            Event("AppliedPayment", [c.F(2)], c.Tok(2, "3,00"), "Voucher"), Event("AppliedPayment", [c.F(3)], c.Tok(3, "1,00"), "Card"),
            Event("Info", [c.F(5)], null), Event("Info", [c.F(6)], null));
        Assert.Equal(["3.00", "1.00"], value.Payments.Select(payment => payment.Amount));
        Assert.DoesNotContain("RepeatedPaymentAmount", value.Warnings);
        Assert.Empty(value.Anomalies!);
    }

    [Fact]
    public void A_footer_payment_detail_cited_as_applied_payments_is_paired_with_the_fiscal_block_and_not_counted_again()
    {
        var c = Payments();
        var value = c.Run([new("Total", [c.F(1)], c.Tok(1, "4,00"))], Item([c.F(0)], c.Tok(0, "4,00")),
            Event("AppliedPayment", [c.F(2)], c.Tok(2, "3,00"), "Voucher"), Event("AppliedPayment", [c.F(3)], c.Tok(3, "1,00"), "Card"),
            Event("AppliedPayment", [c.F(5)], c.Tok(5, "3,00"), "Voucher"), Event("AppliedPayment", [c.F(6)], c.Tok(6, "1,00"), "Card"));
        // The detail section repeats the fiscal block: paired by provenance and method, the repeats are acknowledged, not counted.
        Assert.Equal([("Voucher", "3.00", "L3"), ("Card", "1.00", "L4")],
            value.Payments.Select(payment => (payment.Method, payment.Amount, string.Join('+', payment.FragmentIds))));
        Assert.Contains("PaymentDetailNotCounted", value.Warnings);
        Assert.DoesNotContain("RepeatedPaymentAmount", value.Warnings);
        Assert.Empty(value.Anomalies!);
    }

    [Fact]
    public void A_detail_payment_without_a_counterpart_in_the_fiscal_block_is_counted_and_methods_follow_the_printed_label()
    {
        // The fiscal block lost the electronic amount (read as "1"); the detail section is its only evidence. The interpreter
        // called the meal voucher of the detail a card: its printed label says otherwise.
        var c = new Case(Row("ARTICOLO", "22,0%", "4,00"), Plain("TOTALE 4,00"), Plain("Pagamento elettronico 1"), Plain("Ticket 3,00"),
            Plain("DETTAGLIO FORME DI PAGAMENTO"), Plain("EDENRED ELETT 3,00"), Plain("SATISPAY 1,00"));
        var value = c.Run([new("Total", [c.F(1)], c.Tok(1, "4,00"))], Item([c.F(0)], c.Tok(0, "4,00")),
            Event("AppliedPayment", [c.F(3)], c.Tok(3, "3,00"), "Voucher"),
            Event("AppliedPayment", [c.F(5)], c.Tok(5, "3,00"), "Card"), Event("AppliedPayment", [c.F(6)], c.Tok(6, "1,00"), "Card"));
        Assert.Equal([("Voucher", "3.00"), ("Card", "1.00")], value.Payments.Select(payment => (payment.Method, payment.Amount)));
        Assert.Contains("PaymentMethodFromLabel", value.Warnings);
        Assert.Contains("PaymentDetailNotCounted", value.Warnings);
    }

    [Fact]
    public void Two_equal_payments_of_the_fiscal_block_are_both_counted()
    {
        var c = new Case(Row("ARTICOLO", "22,0%", "10,00"), Plain("TOTALE 10,00"), Plain("Ticket 5,00"), Plain("Ticket 5,00"));
        var value = c.Run([new("Total", [c.F(1)], c.Tok(1, "10,00"))], Item([c.F(0)], c.Tok(0, "10,00")),
            Event("AppliedPayment", [c.F(2)], c.Tok(2, "5,00"), "Voucher"), Event("AppliedPayment", [c.F(3)], c.Tok(3, "5,00"), "Voucher"));
        Assert.Equal(["5.00", "5.00"], value.Payments.Select(payment => payment.Amount));
        Assert.DoesNotContain("PaymentDetailNotCounted", value.Warnings);
    }

    [Fact]
    public void A_meal_voucher_read_as_tender_and_the_amount_paid_read_as_change_are_the_payments_they_label()
    {
        // Shape of a discount store footer: electronic payment, meal voucher, then the amount paid repeated. No cash anywhere.
        var c = new Case(Row("ARTICOLO", "22,0%", "14,00"), Plain("TOTALE COMPLESSIVO 14,00"), Plain("Pagamento elettronico 4,00"),
            Plain("Ticket 10,00"), Plain("Importo pagato 4,00"));
        var value = c.Run([new("Total", [c.F(1)], c.Tok(1, "14,00"))], Item([c.F(0)], c.Tok(0, "14,00")),
            Event("AppliedPayment", [c.F(2)], c.Tok(2, "4,00"), "Card"), Event("Tendered", [c.F(3)], c.Tok(3, "10,00")),
            Event("Change", [c.F(4)], c.Tok(4, "4,00")));
        Assert.Equal([("Card", "4.00", (string?)null, (string?)null), ("Voucher", "10.00", null, null)],
            value.Payments.Select(payment => (payment.Method, payment.Amount, payment.Tendered, payment.Change)));
        Assert.Contains("TenderReadAsPayment", value.Warnings);
        Assert.Contains("PaymentSummaryNotCounted", value.Warnings);
        Assert.Empty(value.Anomalies!);
    }

    [Fact]
    public void A_labelled_change_without_any_cash_tender_is_reported_not_silently_dropped()
    {
        var c = new Case(Row("ARTICOLO", "22,0%", "4,00"), Plain("TOTALE 4,00"), Plain("Carta 4,00"), Plain("RESTO 1,00"));
        var value = c.Run([new("Total", [c.F(1)], c.Tok(1, "4,00"))], Item([c.F(0)], c.Tok(0, "4,00")),
            Event("AppliedPayment", [c.F(2)], c.Tok(2, "4,00"), "Card"), Event("Change", [c.F(3)], c.Tok(3, "1,00")));
        Assert.Equal(["Card"], value.Payments.Select(payment => payment.Method));
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.DroppedEvent && anomaly.Reason == "ChangeWithoutTender");
    }

    [Fact]
    public void Terminal_slip_rows_after_the_total_are_not_skipped_articles_but_an_amount_there_is_still_reported()
    {
        var c = new Case(Row("ARTICOLO", "22,0%", "4,00"), Row("ARTICOLO DUE", "10,0%", "0,"), Plain("TOTALE 4,00"),
            Plain("Carta di credito 4,00"), Row("Esercente ID", "12345678"), Row("TML 10976002", "STAN 2858"), Plain("IMPORTO EUR 9,99"));
        var value = c.Run([new("Total", [c.F(2)], c.Tok(2, "4,00"))], Item([c.F(0)], c.Tok(0, "4,00")),
            Event("AppliedPayment", [c.F(3)], c.Tok(3, "4,00"), "Card"));
        // The skipped article before the total is still an uncited row; the terminal codes after it are not; the unexplained
        // amount after it is still uncovered.
        Assert.Equal([(ReceiptAnomalyCodes.UncitedRow, "L2"), (ReceiptAnomalyCodes.UncoveredAmount, "L7")],
            value.Anomalies!.Select(anomaly => (anomaly.Code, string.Join('+', anomaly.FragmentIds))));
    }

    [Fact]
    public void Cash_is_the_tender_less_the_change_and_an_applied_cash_payment_is_ignored()
    {
        var c = new Case(Plain("CAFFE 3,00"), Plain("PANE 7,00"), Plain("TOTALE 10,00"), Plain("CONTANTI 10,00"),
            Plain("CONSEGNATO 20,00"), Plain("RESTO 10,00"));
        var value = c.Run([new("Total", [c.F(2)], c.Tok(2, "10,00"))], Item([c.F(0)], c.Tok(0, "3,00")), Item([c.F(1)], c.Tok(1, "7,00")),
            Event("AppliedPayment", [c.F(3)], c.Tok(3, "10,00"), "Cash"), Event("Tendered", [c.F(4)], c.Tok(4, "20,00")),
            Event("Change", [c.F(5)], c.Tok(5, "10,00")));
        var cash = Assert.Single(value.Payments);
        Assert.Equal(("Cash", "10.00", "20.00", "10.00"), (cash.Method, cash.Amount, cash.Tendered, cash.Change));
        Assert.Contains("CashAppliedPaymentIgnored", value.Warnings);
        Assert.Empty(value.Anomalies!);
    }

    [Fact]
    public void A_percentage_discount_with_a_trailing_minus_reconciles_with_the_total()
    {
        var c = new Case(Plain("LATTE 12,40"), Plain("PASTA 3,10"), Plain("SCONTO 10% 1,55-"), Plain("TOTALE 13,95"));
        var value = c.Run([new("Total", [c.F(3)], c.Tok(3, "13,95"))], Item([c.F(0)], c.Tok(0, "12,40")), Item([c.F(1)], c.Tok(1, "3,10")),
            Event("Discount", [c.F(2)], c.Tok(2, "1,55-")));
        var total = value.Lines.Sum(line => decimal.Parse(line.LineAmount!, System.Globalization.CultureInfo.InvariantCulture)) +
            decimal.Parse(Assert.Single(value.Adjustments).Amount!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(13.95m, total);
        Assert.Equal("13.95", value.Document.Total);
        Assert.Empty(value.Anomalies!);
    }

    [Fact]
    public void Table_rows_reach_the_interpreter_cell_by_cell_with_empty_cells_and_header_roles_visible()
    {
        var c = new Case(Plain("BANCO SINTETICO"), Head("DESCRIZIONE", "IVA", "PREZZO"), Row("ARTICOLO UNO", "10,0%", "1,50"),
            Row("Offerta generica", "", ""));
        using var prompt = JsonDocument.Parse(ReceiptReferenceAssembler.Prompt(c.Evidence));
        var rows = prompt.RootElement.EnumerateArray().ToArray();
        Assert.False(rows[0].TryGetProperty("role", out _));
        Assert.Equal(("header", "DESCRIZIONE | IVA | PREZZO"), (rows[1].GetProperty("role").GetString(), rows[1].GetProperty("text").GetString()));
        Assert.Equal(("row", "ARTICOLO UNO | 10,0% | 1,50"), (rows[2].GetProperty("role").GetString(), rows[2].GetProperty("text").GetString()));
        Assert.Equal("Offerta generica |  | ", rows[3].GetProperty("text").GetString());
        // The stored printed text and the box quality are the transcriber's, not the presentation.
        var wire = c.Run([]);
        Assert.Equal("Offerta generica", wire.Fragments[3].RawText);
        Assert.Equal(["Detected", "Estimated", "Estimated", "Estimated"], wire.Fragments.Select(fragment => fragment.BoxQuality));
    }

    [Fact]
    public void Facts_are_read_from_the_v5_object_and_from_the_earlier_array()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var v5 = JsonSerializer.Deserialize<AiReceiptReferences>("""
            {"facts":{"merchant":{"refs":["L1"],"token":null},"legalName":null,"vatNumber":{"refs":["L2"],"token":"N3"},"address":null,
              "date":null,"time":null,"number":null,"currency":null,"total":null},
             "events":[{"kind":"Note","refs":["L5"],"amount":null,"quantity":null,"unitPrice":null,"vatRate":null,"method":null,"parent":"L4"},
                       {"kind":"Item","refs":["L4"],"amount":"N9","quantity":null,"unitPrice":null,"vatRate":null,"method":null,"parent":null}]}
            """, options)!;
        Assert.Equal([("Merchant", null), ("VatNumber", "N3")], v5.Facts.Select(fact => (fact.Kind, fact.Token)));
        Assert.Equal(["L4", null], v5.Events.Select(item => item.Parent));
        var v4 = JsonSerializer.Deserialize<AiReceiptReferences>(
            """{"facts":[{"kind":"Total","refs":["L1"],"token":"N1"}],"events":[]}""", options)!;
        Assert.Equal(("Total", "N1"), (v4.Facts[0].Kind, v4.Facts[0].Token));
    }
}

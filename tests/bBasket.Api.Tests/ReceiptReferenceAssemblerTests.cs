using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using Xunit;

namespace bBasket.Api.Tests;

public sealed class ReceiptReferenceAssemblerTests
{
    // Synthetic layout: label and value on separate printed lines, a product-name number that is not a quantity,
    // a trailing-minus discount, cash with change and a prior-document date that must not be the purchase date.
    private const string Layout = """
        image_index=0 text [380, 20, 580, 40]
        BAR SINTETICO
        VIA SINTETICA 1

        image_index=0 table [200, 100, 760, 220]
        <fcel>PRODOTTO 4.0 UNO 11,90 22%<nl>
        <fcel>PRODOTTO DUE 49,00 22%<nl>
        <fcel>SCONTO 1,00-<lcel><nl>

        image_index=0 image [0, 0, 200, 80]
        a logo with a cup

        image_index=0 text [200, 300, 350, 330]
        TOTALE EURO

        image_index=0 text [620, 300, 700, 330]
        59,90

        image_index=0 text [200, 340, 300, 360]
        CONTANTI 70,00

        image_index=0 text [200, 370, 300, 390]
        RESTO 10,10

        image_index=0 text [230, 400, 700, 420]
        *** Sc. 0066-0005 del 17/11/26 ***

        image_index=0 text [180, 430, 410, 450]
        18-11-2026 09:59

        image_index=0 text [180, 450, 450, 470]
        DOC. 0067-0002
        """;

    /// <summary>
    /// A fully valid synthetic receipt by default. <paramref name="editEvent"/> may replace any interpreter event and
    /// <paramref name="withRejectedPayment"/> adds a card payment reusing the grand-total token, which the assembler rejects.
    /// </summary>
    internal static AiReceiptWireExtraction AssembleSynthetic(ReceiptSegmentGeometry geometry,
        Func<AiReceiptEventRef, AiReceiptEventRef>? editEvent = null, bool withRejectedPayment = false)
    {
        var layout = ReceiptLayoutReader.Parse(Layout).Value!;
        var evidence = ReceiptReferenceAssembler.Prepare(layout)!;
        string Token(string printed) => evidence.Tokens.Values.First(token => token.Printed == printed).Id;
        string Line(string start) => evidence.Fragments.Values.First(fragment => fragment.Text.StartsWith(start, StringComparison.Ordinal)).Id;
        AiReceiptEventRef Event(string kind, string[] refs, string? amount, string? quantity = null, string? unit = null,
            string? rate = null, string? method = null) => new(kind, refs, amount, quantity, unit, rate, method);
        var total = Token("59,90");
        List<AiReceiptEventRef> events =
            [Event("Item", [Line("PRODOTTO 4.0")], Token("11,90"), quantity: Token("4.0"), rate: Token("22%")),
             Event("Item", [Line("PRODOTTO DUE")], Token("49,00"), rate: evidence.Tokens.Values.Last(token => token.Printed == "22%").Id),
             Event("Discount", [Line("SCONTO")], Token("1,00-")),
             Event("Tendered", [Line("CONTANTI")], Token("70,00")), Event("Change", [Line("RESTO")], Token("10,10"))];
        // Reuses the grand-total token: the payment is dropped, the receipt is not rejected.
        if (withRejectedPayment) events.Add(Event("AppliedPayment", [Line("59,90")], total, method: "Card"));
        var answer = new AiReceiptReferences(
            [new("Merchant", [Line("BAR")], null), new("Address", [Line("VIA")], null),
             new("Number", [Line("DOC.")], Token("0067-0002")), new("Date", [Line("18-11")], Token("18-11-2026")),
             new("Time", [Line("18-11")], Token("09:59")), new("Currency", [Line("TOTALE")], Token("EURO")),
             new("Total", [Line("TOTALE"), Line("59,90")], total)],
            [.. events.Select(item => editEvent?.Invoke(item) ?? item)]);
        return ReceiptReferenceAssembler.Assemble(evidence, answer, geometry);
    }

    [Fact]
    public void Layout_reader_keeps_printed_rows_and_skips_model_descriptions()
    {
        var layout = ReceiptLayoutReader.Parse(Layout).Value!;
        Assert.False(layout.Incomplete);
        Assert.Equal(["BAR SINTETICO", "VIA SINTETICA 1", "PRODOTTO 4.0 UNO 11,90 22%", "PRODOTTO DUE 49,00 22%", "SCONTO 1,00-", "TOTALE EURO"],
            layout.Lines.Take(6).Select(line => line.Text));
        Assert.DoesNotContain(layout.Lines, line => line.Text.Contains("logo", StringComparison.Ordinal));
        Assert.Equal(new AiBoundingBox(.2m, .14m, .56m, .04m), layout.Lines[3].Bbox);
        Assert.Equal(new AiBoundingBox(.38m, .03m, .2m, .01m), layout.Lines[1].Bbox);
    }

    [Theory]
    [InlineData("image_index=0 text [600, 300, 100, 200]\nX", true, false)]
    [InlineData("image_index=0 text [0, 0, 1006, 10]\nX", true, false)]
    [InlineData("image_index=0 text [0, 0, 1000, 1000]\nX", false, true)]
    public void Layout_reader_keeps_text_with_unknown_position_when_the_box_is_invalid(string text, bool incomplete, bool boxed)
    {
        var layout = ReceiptLayoutReader.Parse(text).Value!;
        Assert.Equal(incomplete, layout.Incomplete);
        Assert.Equal(boxed, Assert.Single(layout.Lines).Bbox is not null);
    }

    [Theory]
    [InlineData("")]
    [InlineData("image_index=0 text [0, 0, 10]\nX")]
    [InlineData("image_index=1 text [0, 0, 10, 10]\nX")]
    public void Layout_without_readable_regions_is_malformed(string text)
        => Assert.Equal(AiFailureCode.MalformedOutput, ReceiptLayoutReader.Parse(text).Failure?.Code);

    [Fact]
    public void Values_come_from_printed_tokens_and_bad_references_drop_only_their_field()
    {
        var geometry = new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1);
        var value = AssembleSynthetic(geometry, withRejectedPayment: true);
        Assert.Equal(("2026-11-18", "09:59", "EUR", "59.90"),
            (value.Document.LocalDate, value.Document.LocalTime, value.Document.Currency, value.Document.Total));
        Assert.Equal(("BAR SINTETICO", "VIA SINTETICA 1", "0067-0002"), (value.Merchant.ChainName, value.Merchant.StoreAddress, value.Document.Number));
        Assert.Equal(["11.90", "49.00"], value.Lines.Select(line => line.LineAmount));
        Assert.All(value.Lines, line => Assert.Equal(22m, line.VatRate));
        // "4.0" is part of the product name: without a printed unit price reproducing the amount it is not a quantity.
        Assert.Null(value.Lines[0].Quantity);
        Assert.Equal("-1.00", Assert.Single(value.Adjustments).Amount);
        var cash = Assert.Single(value.Payments);
        Assert.Equal(("Cash", "59.90", "70.00", "10.10"), (cash.Method, cash.Amount, cash.Tendered, cash.Change));
        Assert.Contains("DroppedReference", value.Warnings);
        Assert.All(value.Fragments, fragment => Assert.Equal("p0-s0", fragment.SegmentId));
        // The rejected payment is no longer silent: it is an anomaly that keeps coverage incomplete.
        Assert.True(value.Coverage.Incomplete);
        var payment = Assert.Single(value.Anomalies!);
        Assert.Equal((ReceiptAnomalyCodes.DroppedEvent, "AppliedPayment", "59,90", "59,90", "TokenAlreadyUsed"),
            (payment.Code, payment.EventKind, payment.RawText, payment.AmountText, payment.Reason));
    }

    [Fact]
    public void A_valid_receipt_has_no_anomaly_and_complete_coverage()
    {
        var value = AssembleSynthetic(new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1));
        Assert.Empty(value.Anomalies!);
        Assert.False(value.Coverage.Incomplete);
        Assert.Empty(value.Warnings);
    }

    [Fact]
    public void A_discount_with_an_invalid_fragment_reference_is_neither_counted_nor_lost()
    {
        var geometry = new ReceiptSegmentGeometry(2, 3, 1000, 0, 1000, 1);
        var value = AssembleSynthetic(geometry, item => item.Kind == "Discount" ? item with { Refs = ["L99"] } : item);
        Assert.Empty(value.Adjustments);
        Assert.Equal(["11.90", "49.00"], value.Lines.Select(line => line.LineAmount));
        Assert.True(value.Coverage.Incomplete);
        Assert.Contains("DroppedReference", value.Warnings);
        var anomaly = Assert.Single(value.Anomalies!);
        Assert.Equal((ReceiptAnomalyCodes.DroppedEvent, "Discount", "SCONTO 1,00-", "1,00-", "InvalidFragmentReference", 2, 3),
            (anomaly.Code, anomaly.EventKind, anomaly.RawText, anomaly.AmountText, anomaly.Reason, anomaly.PageIndex, anomaly.SegmentIndex));
        // The printed fragment is named, so it is not additionally reported as an uncovered amount.
        Assert.Equal(["L5"], anomaly.FragmentIds);
    }

    [Fact]
    public void A_discount_naming_another_rows_token_takes_the_single_amount_printed_in_its_cited_fragment()
    {
        var value = AssembleSynthetic(new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1),
            item => item.Kind == "Discount" ? item with { Amount = "N1" } : item);
        Assert.Equal("-1.00", Assert.Single(value.Adjustments).Amount);
        Assert.Contains("AmountFromCitedFragment", value.Warnings);
    }

    [Fact]
    public void A_multi_row_item_cited_by_its_description_takes_the_adjacent_uncited_amount_row()
    {
        var evidence = ReceiptReferenceAssembler.Prepare(ReceiptLayoutReader.Parse(
            "image_index=0 text [0, 0, 1000, 100]\nBISCOTTI FROLLINI\n2,50\nTOTALE 2,50").Value!)!;
        var amount = evidence.Tokens.Values.First(token => token.Printed == "2,50").Id;
        var total = evidence.Tokens.Values.Last(token => token.Printed == "2,50").Id;
        var answer = new AiReceiptReferences([new("Total", ["L3"], total)], [new("Item", ["L1"], amount, null, null, null, null)]);
        var value = ReceiptReferenceAssembler.Assemble(evidence, answer, new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1));
        var line = Assert.Single(value.Lines);
        Assert.Equal(2, line.FragmentIds.Count);
        Assert.Equal("2.50", line.LineAmount);
        Assert.Empty(value.Anomalies!);
        Assert.Contains("WidenedReference", value.Warnings);
    }

    [Fact]
    public void A_price_column_fragment_on_the_same_visual_row_joins_the_item_but_a_distant_one_does_not()
    {
        // Layout read column by column: descriptions first, then the price column (same rows, later print order).
        var evidence = ReceiptReferenceAssembler.Prepare(ReceiptLayoutReader.Parse(
            "image_index=0 text [100, 100, 400, 110]\nBISCOTTI\n\n" +
            "image_index=0 text [100, 120, 400, 130]\nLATTE\n\n" +
            "image_index=0 text [100, 140, 400, 150]\nTOTALE\n\n" +
            "image_index=0 text [600, 100, 700, 110]\n2,50\n\n" +
            "image_index=0 text [600, 120, 700, 130]\n1,20\n\n" +
            "image_index=0 text [600, 140, 700, 150]\n3,70").Value!)!;
        string Token(string printed) => evidence.Tokens.Values.Single(token => token.Printed == printed).Id;
        string Fragment(string text) => evidence.Fragments.Values.Single(fragment => fragment.Text == text).Id;
        var answer = new AiReceiptReferences([new("Total", [Fragment("TOTALE"), Fragment("3,70")], Token("3,70"))],
            [new("Item", [Fragment("BISCOTTI")], Token("2,50"), null, null, null, null),
             new("Item", [Fragment("BISCOTTI")], Token("1,20"), null, null, null, null)]);
        var value = ReceiptReferenceAssembler.Assemble(evidence, answer, new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1));
        Assert.Equal("2.50", Assert.Single(value.Lines).LineAmount);
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Reason == "TokenOutsideCitedFragments");
    }

    [Fact]
    public void Widening_never_takes_a_row_another_event_cites()
    {
        var evidence = ReceiptReferenceAssembler.Prepare(ReceiptLayoutReader.Parse(
            "image_index=0 text [0, 0, 1000, 100]\nBISCOTTI FROLLINI\nLATTE 1,20\nTOTALE 1,20").Value!)!;
        var latte = evidence.Tokens.Values.First(token => token.Printed == "1,20").Id;
        var total = evidence.Tokens.Values.Last(token => token.Printed == "1,20").Id;
        var answer = new AiReceiptReferences([new("Total", ["L3"], total)],
            [new("Item", ["L1"], latte, null, null, null, null), new("Item", ["L2"], latte, null, null, null, null)]);
        var value = ReceiptReferenceAssembler.Assemble(evidence, answer, new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1));
        // The first item names a token printed in a row another event cites: it keeps its own row, without an amount, to review.
        Assert.Equal([null, "1.20"], value.Lines.Select(line => line.LineAmount));
        Assert.All(value.Lines, line => Assert.Single(line.FragmentIds));
        var anomaly = Assert.Single(value.Anomalies!);
        Assert.Equal((ReceiptAnomalyCodes.UnreadAmount, "TokenOutsideCitedFragments"), (anomaly.Code, anomaly.Reason));
    }

    // Supermarket-style rows read by column: article code, description and price are separate printed fragments, the price on
    // the visual row of its description. Synthetic text, no real receipt content.
    private static (ReceiptEvidence Evidence, Func<string, string> Token, Func<string, string> Fragment) CodeRows()
    {
        var evidence = ReceiptReferenceAssembler.Prepare(ReceiptLayoutReader.Parse(
            "image_index=0 text [100, 100, 300, 110]\n1111111111111\n\n" +
            "image_index=0 text [100, 112, 300, 122]\nLATTE INTERO !\n\n" +
            "image_index=0 text [600, 110, 700, 120]\n0.99 A\n\n" +
            "image_index=0 text [100, 124, 300, 134]\n2222222222222\n\n" +
            "image_index=0 text [100, 136, 300, 146]\nPANE CASERECCIO !\n\n" +
            "image_index=0 text [600, 134, 700, 144]\n1,66 A\n\n" +
            "image_index=0 text [100, 160, 300, 170]\nTOTALE EURO\n\n" +
            "image_index=0 text [600, 160, 700, 170]\n2,65").Value!)!;
        return (evidence, printed => evidence.Tokens.Values.Single(token => token.Printed == printed).Id,
            text => evidence.Fragments.Values.Single(fragment => fragment.Text.StartsWith(text, StringComparison.Ordinal)).Id);
    }

    [Fact]
    public void Items_between_article_code_rows_are_accepted_when_each_names_its_own_price_token()
    {
        var (evidence, token, fragment) = CodeRows();
        var answer = new AiReceiptReferences([new("Total", [fragment("TOTALE"), fragment("2,65")], token("2,65"))],
            [new("Item", [fragment("LATTE"), fragment("0.99")], token("0.99"), null, null, null, null),
             new("Item", [fragment("PANE"), fragment("1,66")], token("1,66"), null, null, null, null)]);
        var value = ReceiptReferenceAssembler.Assemble(evidence, answer, new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1));
        Assert.Equal(["0.99", "1.66"], value.Lines.Select(line => line.LineAmount));
        Assert.Empty(value.Anomalies!);
    }

    [Fact]
    public void An_item_whose_amount_token_belongs_to_a_later_row_takes_the_single_amount_printed_in_its_cited_rows()
    {
        // The interpreter cites the right rows but names the next item's price token (observed live). The cited rows print
        // exactly one unused amount, which becomes the line amount; the named token is not consumed, so the next item keeps it.
        var (evidence, token, fragment) = CodeRows();
        var answer = new AiReceiptReferences([new("Total", [fragment("TOTALE"), fragment("2,65")], token("2,65"))],
            [new("Item", [fragment("LATTE"), fragment("0.99")], token("1,66"), null, null, null, null),
             new("Item", [fragment("PANE"), fragment("1,66")], token("1,66"), null, null, null, null)]);
        var value = ReceiptReferenceAssembler.Assemble(evidence, answer, new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1));
        Assert.Equal(["0.99", "1.66"], value.Lines.Select(line => line.LineAmount));
        Assert.Empty(value.Anomalies!);
        Assert.Contains("AmountFromCitedFragment", value.Warnings);
    }

    [Fact]
    public void A_wrong_amount_token_is_not_repaired_when_the_cited_rows_print_no_single_amount()
    {
        var (evidence, token, fragment) = CodeRows();
        var answer = new AiReceiptReferences([new("Total", [fragment("TOTALE"), fragment("2,65")], token("2,65"))],
            [new("Item", [fragment("LATTE")], token("1,66"), null, null, null, null),
             new("Item", [fragment("PANE"), fragment("1,66")], token("1,66"), null, null, null, null)]);
        var value = ReceiptReferenceAssembler.Assemble(evidence, answer, new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1));
        // The first item keeps its row with no amount (the model named a token of another row); the printed price row stays visible.
        Assert.Equal([null, "1.66"], value.Lines.Select(line => line.LineAmount));
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.UnreadAmount && anomaly.Reason == "TokenOutsideCitedFragments");
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.UncoveredAmount && anomaly.RawText == "0.99 A");
        Assert.True(value.Coverage.Incomplete);
    }

    // Three printed lines: an item, an extra amount line and the total.
    private static (ReceiptEvidence Evidence, Func<string, string> Token) Basket(string middle)
    {
        var evidence = ReceiptReferenceAssembler.Prepare(ReceiptLayoutReader.Parse(
            $"image_index=0 text [0, 0, 1000, 100]\nPOMODORI 3,54\n{middle}\nTOTALE 6,04").Value!)!;
        return (evidence, printed => evidence.Tokens.Values.Last(token => token.Printed == printed).Id);
    }

    [Fact]
    public void A_printed_amount_no_accepted_event_covers_is_an_uncovered_amount_anomaly()
    {
        var (evidence, token) = Basket("BISCOTTI 2,50");
        var answer = new AiReceiptReferences([new("Total", ["L3"], token("6,04"))],
            [new("Item", ["L1"], token("3,54"), null, null, null, null)]);
        var value = ReceiptReferenceAssembler.Assemble(evidence, answer, new ReceiptSegmentGeometry(0, 1, 1000, 0, 1000, 1));
        var anomaly = Assert.Single(value.Anomalies!);
        Assert.Equal((ReceiptAnomalyCodes.UncoveredAmount, "BISCOTTI 2,50", "2,50", "UncoveredPrintedAmount", 1), (anomaly.Code, anomaly.RawText,
            anomaly.AmountText, anomaly.Reason, anomaly.SegmentIndex));
        Assert.Equal(["L2"], anomaly.FragmentIds);
        Assert.True(value.Coverage.Incomplete);
    }

    [Fact]
    public void Informational_and_repeated_total_lines_do_not_raise_uncovered_amounts()
    {
        var (evidence, token) = Basket("SUBTOTALE 6,04");
        var info = ReceiptReferenceAssembler.Assemble(evidence, new AiReceiptReferences([new("Total", ["L3"], token("6,04"))],
            [new("Item", ["L1"], token("3,54"), null, null, null, null)]), new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1));
        Assert.Empty(info.Anomalies!);

        (evidence, token) = Basket("PUNTI 12,00");
        var acknowledged = ReceiptReferenceAssembler.Assemble(evidence, new AiReceiptReferences([new("Total", ["L3"], token("6,04"))],
            [new("Item", ["L1"], token("3,54"), null, null, null, null), new("Info", ["L2"], null, null, null, null, null)]),
            new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1));
        Assert.Empty(acknowledged.Anomalies!);
        Assert.False(acknowledged.Coverage.Incomplete);
    }

    [Fact]
    public void A_total_fact_with_an_unprinted_token_is_a_dropped_field_anomaly()
    {
        var (evidence, token) = Basket("BISCOTTI 2,50");
        var answer = new AiReceiptReferences([new("Total", ["L3"], token("3,54"))],
            [new("Item", ["L1"], token("3,54"), null, null, null, null), new("Item", ["L2"], token("2,50"), null, null, null, null)]);
        var value = ReceiptReferenceAssembler.Assemble(evidence, answer, new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1));
        Assert.Null(value.Document.Total);
        var anomaly = Assert.Single(value.Anomalies!);
        Assert.Equal((ReceiptAnomalyCodes.DroppedField, "Total", "TOTALE 6,04", "6,04"), (anomaly.Code, anomaly.EventKind,
            anomaly.RawText, anomaly.AmountText));
    }

    [Fact]
    public void A_rejected_optional_line_field_is_reported_without_dropping_the_line()
    {
        var (evidence, token) = Basket("BISCOTTI 2,50");
        var answer = new AiReceiptReferences([new("Total", ["L3"], token("6,04"))],
            [new("Item", ["L1"], token("3,54"), "N5", null, null, null), new("Item", ["L2"], token("2,50"), null, null, null, null)]);
        var value = ReceiptReferenceAssembler.Assemble(evidence, answer, new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1));
        Assert.Equal(2, value.Lines.Count);
        var anomaly = Assert.Single(value.Anomalies!);
        Assert.Equal((ReceiptAnomalyCodes.DroppedField, "Item.Quantity", "UnknownToken"), (anomaly.Code, anomaly.EventKind, anomaly.Reason));
    }

    [Fact]
    public void Quantity_and_unit_price_are_kept_when_they_reproduce_the_line_amount()
    {
        var evidence = ReceiptReferenceAssembler.Prepare(ReceiptLayoutReader.Parse(
            "image_index=0 text [0, 0, 1000, 100]\nPOMODORI\n6 X 0,59\n3,54").Value!)!;
        string Token(string printed) => evidence.Tokens.Values.Single(token => token.Printed == printed).Id;
        var answer = new AiReceiptReferences([], [new("Item", ["L001", "L002", "L003"], Token("3,54"), Token("6"), Token("0,59"), null, null),
            new("Item", ["L999"], Token("3,54"), null, null, null, null)]);
        var value = ReceiptReferenceAssembler.Assemble(evidence, answer, new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1));
        var line = Assert.Single(value.Lines);
        Assert.Equal(("6", "0.59", "Printed"), (line.Quantity, line.UnitPrice, line.QuantitySource));
        Assert.True(value.Coverage.Incomplete);
    }

    // Synthetic fiscal footer (fictional store): two articles, the grand total row, the VAT share, an electronic payment and the
    // amount paid repeated. totalRow is the printed total row: its label alone (amount lost in transcription) or label and amount.
    private static (ReceiptEvidence Evidence, Func<string, string> Line, Func<string, string> Amount) Footer(string totalRow,
        string paymentRow = "PAGAMENTO ELETTRONICO 3,39")
    {
        var evidence = ReceiptReferenceAssembler.Prepare(ReceiptLayoutReader.Parse(
            "image_index=0 text [80, 100, 920, 120]\nLATTE INTERO 1L 1,29\n\n" +
            "image_index=0 text [80, 130, 920, 150]\nPANE INTEGRALE 2,10\n\n" +
            $"image_index=0 text [80, 180, {(totalRow.Any(char.IsAsciiDigit) ? 920 : 450)}, 200]\n{totalRow}\n\n" +
            "image_index=0 text [80, 210, 920, 230]\nDI CUI IVA 0,31\n\n" +
            $"image_index=0 text [80, 240, 920, 260]\n{paymentRow}\n\n" +
            "image_index=0 text [80, 270, 920, 290]\nIMPORTO PAGATO 3,39\n\n" +
            "image_index=0 text [300, 320, 700, 340]\n07-12-2026 10:15").Value!)!;
        string Line(string start) => evidence.Fragments.Values.Single(fragment => fragment.Text.StartsWith(start, StringComparison.Ordinal)).Id;
        string Amount(string start) => evidence.Tokens.Values.Last(token => token.FragmentId == Line(start) && token.Form == "money").Id;
        return (evidence, Line, Amount);
    }

    // The interpreter answer of the observed runs: the total names the payment's token, the payment names it too.
    private static AiReceiptWireExtraction AssembleFooter(ReceiptEvidence evidence, Func<string, string> line, Func<string, string> amount,
        string[] totalRefs, string paymentRow)
        => ReceiptReferenceAssembler.Assemble(evidence, new AiReceiptReferences(
            [new("Date", [line("07-12")], evidence.Tokens.Values.Single(token => token.Form == "date").Id),
             new("Total", totalRefs.Select(line).ToArray(), amount(paymentRow))],
            [new("Item", [line("LATTE")], amount("LATTE"), null, null, null, null),
             new("Item", [line("PANE")], amount("PANE"), null, null, null, null),
             new("Info", [line("DI CUI")], amount("DI CUI"), null, null, null, null),
             new("AppliedPayment", [line(paymentRow)], amount(paymentRow), null, null, null, "Card"),
             new("Info", [line("IMPORTO")], amount("IMPORTO"), null, null, null, null)]),
            new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1));

    private static decimal LinesDue(AiReceiptWireExtraction value)
        => value.Lines.Sum(item => decimal.Parse(item.LineAmount!, System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void A_total_naming_the_payment_amount_takes_its_own_labelled_row_and_the_payment_is_kept()
    {
        var (evidence, line, amount) = Footer("TOTALE COMPLESSIVO 3,39");
        var value = AssembleFooter(evidence, line, amount, ["TOTALE", "PAGAMENTO", "IMPORTO"], "PAGAMENTO");
        // The total is the amount printed on its own row, the payment the amount printed on its row: two printed tokens for two
        // claims, and lines, total and payment reconcile without any of them confirming itself.
        Assert.Equal("3.39", value.Document.Total);
        Assert.Equal(line("TOTALE"), value.Document.Evidence.Total);
        var payment = Assert.Single(value.Payments);
        Assert.Equal(("Card", "3.39"), (payment.Method, payment.Amount));
        Assert.Equal([line("PAGAMENTO")], payment.FragmentIds);
        Assert.Equal(3.39m, LinesDue(value));
        Assert.Empty(value.Anomalies!);
        Assert.False(value.Coverage.Incomplete);
        Assert.Contains("AmountFromCitedFragment", value.Warnings);
        Assert.DoesNotContain("DroppedReference", value.Warnings);
    }

    [Theory]
    [InlineData("TOTALE", "PAGAMENTO", "IMPORTO")]
    [InlineData("PAGAMENTO")]
    public void A_total_naming_the_payment_amount_without_its_own_printed_amount_keeps_the_payment_and_is_reported(params string[] totalRefs)
    {
        // The total row was read without its amount (observed): the total is never rebuilt from the payment or from the amount paid
        // repeated ("IMPORTO PAGATO" names no total), so it is missing and reported; the payment keeps its own printed amount.
        var (evidence, line, amount) = Footer("TOTALE COMPLESSIVO");
        var value = AssembleFooter(evidence, line, amount, totalRefs, "PAGAMENTO");
        var payment = Assert.Single(value.Payments);
        Assert.Equal(("Card", "3.39"), (payment.Method, payment.Amount));
        Assert.Equal(3.39m, LinesDue(value));
        Assert.Null(value.Document.Total);
        Assert.Contains("MissingFact:Total", value.Warnings);
        var anomaly = Assert.Single(value.Anomalies!);
        Assert.Equal((ReceiptAnomalyCodes.DroppedField, "Total", "TokenAlreadyUsed", "3,39"),
            (anomaly.Code, anomaly.EventKind, anomaly.Reason, anomaly.AmountText));
        Assert.True(value.Coverage.Incomplete);
    }

    [Fact]
    public void A_total_row_printing_another_value_than_the_one_named_is_not_taken()
    {
        var (evidence, line, amount) = Footer("TOTALE COMPLESSIVO 3,93");
        var value = AssembleFooter(evidence, line, amount, ["TOTALE", "PAGAMENTO"], "PAGAMENTO");
        Assert.Null(value.Document.Total);
        Assert.Equal("3.39", Assert.Single(value.Payments).Amount);
        Assert.Contains(value.Anomalies!, anomaly => (anomaly.Code, anomaly.EventKind, anomaly.Reason) ==
            (ReceiptAnomalyCodes.DroppedField, "Total", "TokenAlreadyUsed"));
        Assert.True(value.Coverage.Incomplete);
    }

    [Fact]
    public void A_row_naming_a_total_and_a_payment_method_keeps_todays_behaviour()
    {
        // "TOTALE CARTA 3,39" is not a payment row only: the total keeps the token, the payment naming it is reported.
        var (evidence, line, amount) = Footer("TOTALE COMPLESSIVO", "TOTALE CARTA 3,39");
        var value = AssembleFooter(evidence, line, amount, ["TOTALE CARTA"], "TOTALE CARTA");
        Assert.Equal("3.39", value.Document.Total);
        Assert.Empty(value.Payments);
        var anomaly = Assert.Single(value.Anomalies!);
        Assert.Equal((ReceiptAnomalyCodes.DroppedEvent, "AppliedPayment", "TokenAlreadyUsed"), (anomaly.Code, anomaly.EventKind, anomaly.Reason));
        Assert.True(value.Coverage.Incomplete);
    }
}

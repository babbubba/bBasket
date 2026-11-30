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

    internal static AiReceiptWireExtraction AssembleSynthetic(ReceiptSegmentGeometry geometry, Func<string, string>? edit = null)
    {
        var layout = ReceiptLayoutReader.Parse(Layout).Value!;
        var evidence = ReceiptReferenceAssembler.Prepare(layout)!;
        string Token(string printed) => evidence.Tokens.Values.First(token => token.Printed == printed).Id;
        string Line(string start) => evidence.Fragments.Values.First(fragment => fragment.Text.StartsWith(start, StringComparison.Ordinal)).Id;
        AiReceiptEventRef Event(string kind, string[] refs, string? amount, string? quantity = null, string? unit = null,
            string? rate = null, string? method = null) => new(kind, refs, amount, quantity, unit, rate, method);
        var total = Token("59,90");
        var answer = new AiReceiptReferences(
            [new("Merchant", [Line("BAR")], null), new("Address", [Line("VIA")], null),
             new("Number", [Line("DOC.")], Token("0067-0002")), new("Date", [Line("18-11")], Token("18-11-2026")),
             new("Time", [Line("18-11")], Token("09:59")), new("Currency", [Line("TOTALE")], Token("EURO")),
             new("Total", [Line("TOTALE"), Line("59,90")], total)],
            [Event("Item", [Line("PRODOTTO 4.0")], Token("11,90"), quantity: Token("4.0"), rate: Token("22%")),
             Event("Item", [Line("PRODOTTO DUE")], Token("49,00"), rate: evidence.Tokens.Values.Last(token => token.Printed == "22%").Id),
             Event("Discount", [Line("SCONTO")], Token("1,00-")),
             Event("Tendered", [Line("CONTANTI")], Token("70,00")), Event("Change", [Line("RESTO")], Token("10,10")),
             // Reuses the grand-total token: the payment is dropped, the receipt is not rejected.
             Event("AppliedPayment", [Line("59,90")], total, method: "Card")]);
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
    [InlineData("image_index=0 text [0, 0, 1001, 10]\nX", true, false)]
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
        var value = AssembleSynthetic(geometry);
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
        Assert.False(value.Coverage.Incomplete);
        Assert.All(value.Fragments, fragment => Assert.Equal("p0-s0", fragment.SegmentId));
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
}

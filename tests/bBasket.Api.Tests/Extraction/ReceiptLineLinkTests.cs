using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using Xunit;
using Sheet = bBasket.Api.Tests.Extraction.ReceiptAmountIntegrityTests.Sheet;

namespace bBasket.Api.Tests.Extraction;

/// <summary>
/// GEO-G3 (contract B): discounts and quantity details linked to their article as visual evidence only
/// (<see cref="ReceiptLineLinkRule"/>). The rule reads the assembled segment and emits a link only when nothing else can explain
/// the row; anything ambiguous emits nothing. All content is invented: fictional articles and amounts, no real receipt.
/// </summary>
public sealed class ReceiptLineLinkTests
{
    private const decimal PriceColumn = .7m;
    private static decimal Row(int index) => .10m + .05m * index;

    private static AiReceiptEventRef Ev(string kind, string[] refs, string? amount, string? quantity = null, string? unitPrice = null,
        string? parent = null)
        => new(kind, refs, amount, quantity, unitPrice, null, null, parent);

    private static AiReceiptExtraction Checkpoint(AiReceiptWireExtraction value) => ReceiptExtractionWireMapper.ToCheckpoint(value);

    private static AiReceiptFactRef Total((string Description, string Price, string Amount) total)
        => new("Total", [total.Description, total.Price], total.Amount);

    // ---- Through the real assembler ---------------------------------------------------------------------------------------

    [Fact]
    public void A_discount_printed_right_after_its_article_is_linked_to_it_and_the_next_article_gets_nothing()
    {
        var s = new Sheet();
        var alfa = s.Article("ARTICOLO ALFA", "1,50", Row(0));
        var discount = s.Article("SCONTO", "0,30-", Row(1));
        var beta = s.Article("ARTICOLO BETA", "2,00", Row(2));
        var total = s.Article("TOTALE", "3,20", Row(4));
        var value = Checkpoint(s.Run([Total(total)], Ev("Item", [alfa.Description, alfa.Price], alfa.Amount),
            Ev("Discount", [discount.Description, discount.Price], discount.Amount),
            Ev("Item", [beta.Description, beta.Price], beta.Amount)));
        Assert.Single(value.Adjustments);

        var link = Assert.Single(ReceiptLineLinkRule.Derive(value));
        Assert.Equal(ReceiptLineLinkRule.Discount, link.Kind);
        Assert.Equal(value.Lines.Single(line => line.LineAmount == "1.50").Sequence, link.LineSequence);
        Assert.Equal([discount.Description, discount.Price], link.FragmentIds);
    }

    [Fact]
    public void A_discount_printed_at_the_top_with_no_article_before_it_is_not_linked()
    {
        var s = new Sheet();
        var discount = s.Article("SCONTO", "0,30-", Row(0));
        var alfa = s.Article("ARTICOLO ALFA", "1,50", Row(1));
        var total = s.Article("TOTALE", "1,20", Row(3));
        var value = Checkpoint(s.Run([Total(total)], Ev("Discount", [discount.Description, discount.Price], discount.Amount),
            Ev("Item", [alfa.Description, alfa.Price], alfa.Amount)));
        Assert.Single(value.Adjustments);

        Assert.Empty(ReceiptLineLinkRule.Derive(value));
    }

    [Fact]
    public void A_discount_printed_after_a_subtotal_row_is_not_linked_to_the_article_above_it()
    {
        var s = new Sheet();
        var alfa = s.Article("ARTICOLO ALFA", "1,50", Row(0));
        var subtotal = s.Article("SUBTOTALE", "1,50", Row(1));
        var discount = s.Article("SCONTO", "0,30-", Row(2));
        var total = s.Article("TOTALE", "1,20", Row(4));
        var value = Checkpoint(s.Run([Total(total)], Ev("Item", [alfa.Description, alfa.Price], alfa.Amount),
            Ev("Info", [subtotal.Description, subtotal.Price], null),
            Ev("Discount", [discount.Description, discount.Price], discount.Amount)));
        Assert.Single(value.Adjustments);

        Assert.Empty(ReceiptLineLinkRule.Derive(value));
    }

    [Fact]
    public void Two_discounts_in_a_row_link_only_the_first_and_a_discount_larger_than_its_article_is_not_linked()
    {
        var s = new Sheet();
        var alfa = s.Article("ARTICOLO ALFA", "1,50", Row(0));
        var first = s.Article("SCONTO", "0,30-", Row(1));
        var second = s.Article("SCONTO", "0,20-", Row(2));
        var beta = s.Article("ARTICOLO BETA", "0,50", Row(3));
        var large = s.Article("SCONTO", "0,60-", Row(4));
        var total = s.Article("TOTALE", "0,90", Row(6));
        var value = Checkpoint(s.Run([Total(total)], Ev("Item", [alfa.Description, alfa.Price], alfa.Amount),
            Ev("Discount", [first.Description, first.Price], first.Amount),
            Ev("Discount", [second.Description, second.Price], second.Amount),
            Ev("Item", [beta.Description, beta.Price], beta.Amount),
            Ev("Discount", [large.Description, large.Price], large.Amount)));
        Assert.Equal(3, value.Adjustments.Count);

        var link = Assert.Single(ReceiptLineLinkRule.Derive(value));
        Assert.Equal([first.Description, first.Price], link.FragmentIds);
    }

    [Fact]
    public void A_discount_after_an_article_and_its_annotation_row_is_linked_to_that_article()
    {
        var s = new Sheet();
        var alfa = s.Article("ARTICOLO ALFA", "1,50", Row(0));
        var note = s.Line("Offerta settimanale", Row(1));
        var discount = s.Article("SCONTO", "0,30-", Row(2));
        var total = s.Article("TOTALE", "1,20", Row(4));
        var value = Checkpoint(s.Run([Total(total)], Ev("Item", [alfa.Description, alfa.Price], alfa.Amount),
            Ev("Note", [note], null, parent: alfa.Description), Ev("Discount", [discount.Description, discount.Price], discount.Amount)));
        Assert.Contains(note, Assert.Single(value.Lines).AnnotationFragmentIds!);

        var link = Assert.Single(ReceiptLineLinkRule.Derive(value));
        Assert.Equal((value.Lines[0].Sequence, ReceiptLineLinkRule.Discount), (link.LineSequence, link.Kind));
    }

    [Fact]
    public void A_quantity_detail_row_the_answer_does_not_cite_is_linked_to_the_article_above_it()
    {
        var s = new Sheet();
        var alfa = s.Article("ARTICOLO ALFA", "1,78", Row(0));
        var detail = s.Line("2 x 0,89", Row(1));
        s.Token(detail, "2", "integer", 2m);
        s.Money(detail, "0,89");
        var total = s.Article("TOTALE", "1,78", Row(3));
        var value = Checkpoint(s.Run([Total(total)], Ev("Item", [alfa.Description, alfa.Price], alfa.Amount)));
        Assert.DoesNotContain(value.Lines, line => line.FragmentIds.Contains(detail));

        var link = Assert.Single(ReceiptLineLinkRule.Derive(value));
        Assert.Equal((value.Lines[0].Sequence, ReceiptLineLinkRule.QuantityDetail, detail),
            (link.LineSequence, link.Kind, Assert.Single(link.FragmentIds)));
    }

    // ---- Hand-built segments (shapes the assembler output can take) -------------------------------------------------------

    private static AiReceiptFragment Fragment(int order, string text, string kind = "Unknown")
        => new($"L{order}", 0, "p0-s0", order, text, kind, new AiBoundingBox(.1m, .05m * order, .8m, .04m), "Estimated");

    private static AiReceiptLine Line(int sequence, string amount, params string[] fragments)
        => new(sequence, "", "Product", null, "Unknown", null, null, "Unknown", amount, null, null, 0, fragments, []);

    private static AiReceiptAdjustment Discount(string amount, params string[] fragments)
        => new(fragments, "", null, amount, "Discount", "Counted", "Unknown", []);

    private static AiReceiptExtraction Segment(AiReceiptFragment[] fragments, AiReceiptLine[] lines, AiReceiptAdjustment[]? adjustments = null)
        => new(new AiReceiptMerchant(null, null, null, null, null, []), new AiReceiptDocument(null, null, null, null, null, null, null, []),
            new AiReceiptCoverage([0], false), fragments, lines, adjustments ?? [], [], []);

    [Fact]
    public void A_discount_whose_fragments_straddle_another_article_has_two_candidates_and_is_not_linked()
    {
        var value = Segment([Fragment(1, "ARTICOLO ALFA 1,50"), Fragment(2, "SCONTO"), Fragment(3, "ARTICOLO BETA 2,00"),
                Fragment(4, "-0,30", "Discount")],
            [Line(1, "1.50", "L1"), Line(2, "2.00", "L3")], [Discount("-0.30", "L2", "L4")]);

        Assert.Empty(ReceiptLineLinkRule.Derive(value));
    }

    [Fact]
    public void A_discount_after_a_row_cited_by_two_articles_has_two_candidates_and_is_not_linked()
    {
        var value = Segment([Fragment(1, "ARTICOLO ALFA BETA 1,50"), Fragment(2, "SCONTO -0,30", "Discount")],
            [Line(1, "1.50", "L1"), Line(2, "1.50", "L1")], [Discount("-0.30", "L2")]);

        Assert.Empty(ReceiptLineLinkRule.Derive(value));
    }

    [Fact]
    public void A_discount_naming_a_different_line_or_with_a_positive_amount_is_not_linked()
    {
        var fragments = new[] { Fragment(1, "ARTICOLO ALFA 1,50"), Fragment(2, "SCONTO -0,30", "Discount") };
        var named = Segment(fragments, [Line(1, "1.50", "L1")], [Discount("-0.30", "L2") with { LineSequence = 7 }]);
        var positive = Segment(fragments, [Line(1, "1.50", "L1")], [Discount("0.30", "L2")]);
        var same = Segment(fragments, [Line(1, "1.50", "L1")], [Discount("-0.30", "L2") with { LineSequence = 1 }]);

        Assert.Empty(ReceiptLineLinkRule.Derive(named));
        Assert.Empty(ReceiptLineLinkRule.Derive(positive));
        Assert.Single(ReceiptLineLinkRule.Derive(same));
    }

    [Theory]
    [InlineData("n. 6 × 0,23", "1.38")]
    [InlineData("2 x 0,89", "1.78")]
    [InlineData("2 X 0,89 1,78", "1.78")]
    [InlineData("1,234 kg x 2,49 €/kg", "3.07")]
    [InlineData("0,350 kg x 12,00 EUR/kg", "4.20")]
    public void A_quantity_detail_printed_right_under_its_article_is_linked_when_it_reproduces_the_amount(string detail, string amount)
    {
        var value = Segment([Fragment(1, "ARTICOLO ALFA"), Fragment(2, detail), Fragment(3, "ARTICOLO BETA 2,00")],
            [Line(1, amount, "L1"), Line(2, "2.00", "L3")]);

        var link = Assert.Single(ReceiptLineLinkRule.Derive(value));
        Assert.Equal((1, ReceiptLineLinkRule.QuantityDetail, "L2"), (link.LineSequence, link.Kind, Assert.Single(link.FragmentIds)));
    }

    [Theory]
    [InlineData("2 x 0,89", "1.79")] // does not reproduce the article's amount
    [InlineData("2 x 0,89 1,77", "1.78")] // printed total disagrees
    [InlineData("PROMO 2 x 0,89", "1.78")] // a description, not a detail
    public void A_quantity_detail_that_does_not_fit_its_article_is_not_linked(string detail, string amount)
    {
        var value = Segment([Fragment(1, "ARTICOLO ALFA"), Fragment(2, detail)], [Line(1, amount, "L1")]);

        Assert.Empty(ReceiptLineLinkRule.Derive(value));
    }

    [Fact]
    public void A_quantity_detail_under_a_non_article_row_or_already_cited_by_the_line_is_not_linked()
    {
        var underHeader = Segment([Fragment(1, "DESCRIZIONE PREZZO"), Fragment(2, "2 x 0,89"), Fragment(3, "ARTICOLO ALFA 1,78")],
            [Line(1, "1.78", "L3")]);
        var cited = Segment([Fragment(1, "ARTICOLO ALFA"), Fragment(2, "2 x 0,89 1,78")], [Line(1, "1.78", "L1", "L2")]);

        Assert.Empty(ReceiptLineLinkRule.Derive(underHeader));
        Assert.Empty(ReceiptLineLinkRule.Derive(cited));
    }

    [Fact]
    public void A_discount_after_an_articles_linked_quantity_detail_is_linked_to_that_article()
    {
        var value = Segment([Fragment(1, "ARTICOLO ALFA"), Fragment(2, "2 x 0,89"), Fragment(3, "SCONTO -0,30", "Discount")],
            [Line(1, "1.78", "L1")], [Discount("-0.30", "L3")]);

        var links = ReceiptLineLinkRule.Derive(value);
        Assert.Equal([(1, ReceiptLineLinkRule.QuantityDetail), (1, ReceiptLineLinkRule.Discount)],
            links.Select(link => (link.LineSequence, link.Kind)));
    }

    [Fact]
    public void Deriving_links_never_changes_the_assembled_segment()
    {
        var s = new Sheet();
        var alfa = s.Article("ARTICOLO ALFA", "1,50", Row(0));
        var discount = s.Article("SCONTO", "0,30-", Row(1));
        var total = s.Article("TOTALE", "1,20", Row(3));
        var value = Checkpoint(s.Run([Total(total)], Ev("Item", [alfa.Description, alfa.Price], alfa.Amount),
            Ev("Discount", [discount.Description, discount.Price], discount.Amount)));
        var before = JsonSerializer.Serialize(value, JsonSerializerOptions.Web);

        Assert.Single(ReceiptLineLinkRule.Derive(value));
        Assert.Equal(before, JsonSerializer.Serialize(value, JsonSerializerOptions.Web));
    }

    // ---- Read side (extraction endpoint) -----------------------------------------------------------------------------------

    [Fact]
    public void Read_side_keeps_links_of_current_lines_and_printed_fragments_only()
    {
        Guid alfa = Guid.NewGuid(), gone = Guid.NewGuid(), printed = Guid.NewGuid(), deleted = Guid.NewGuid();
        var links = new[]
        {
            new ReceiptExtractionLineLink(alfa, gone, [printed, deleted], ReceiptLineLinkRule.Discount),
            new ReceiptExtractionLineLink(gone, null, [printed], ReceiptLineLinkRule.Discount),
            new ReceiptExtractionLineLink(alfa, null, [deleted], ReceiptLineLinkRule.QuantityDetail)
        };

        var current = ReceiptLineLinkRule.Current(links, new HashSet<Guid> { alfa }, new HashSet<Guid> { printed });

        var link = Assert.Single(current!);
        Assert.Equal((alfa, (Guid?)null, ReceiptLineLinkRule.Discount), (link.LineIdentityId, link.LinkedLineIdentityId, link.Kind));
        Assert.Equal([printed], link.FragmentIds);
        Assert.Null(ReceiptLineLinkRule.Current(null, new HashSet<Guid> { alfa }, new HashSet<Guid> { printed }));
        Assert.Null(ReceiptLineLinkRule.Current(links, new HashSet<Guid>(), new HashSet<Guid> { printed }));
    }
}

/// <summary>GEO-G3 contract B in the OpenAPI document: lineLinks is an optional field of the review, next to lineAnnotations.</summary>
public sealed class ReceiptLineLinkContractTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task The_review_exposes_optional_line_links_next_to_the_annotations()
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var schemas = body.RootElement.GetProperty("components").GetProperty("schemas");
        var review = schemas.GetProperty("ReceiptReviewDetails").GetProperty("properties");
        Assert.True(review.TryGetProperty("lineAnnotations", out _));
        Assert.Contains("null", review.GetProperty("lineLinks").GetProperty("type").EnumerateArray().Select(item => item.GetString()));
        var link = schemas.GetProperty("ReceiptExtractionLineLink");
        Assert.Equal(["fragmentIds", "kind", "lineIdentityId", "linkedLineIdentityId"],
            link.GetProperty("properties").EnumerateObject().Select(item => item.Name).Order(StringComparer.Ordinal));
    }
}

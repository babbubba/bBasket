using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using Xunit;
using Sheet = bBasket.Api.Tests.Extraction.ReceiptAmountIntegrityTests.Sheet;

namespace bBasket.Api.Tests.Extraction;

/// <summary>
/// EVR1 round 2: regressions from the second economic review (MJ1, MJ2, mn2, mn3, mn4, mn6). Synthetic rows only (Detected boxes
/// 0.02 high, rows every 0.05, price column at x = 0.7). Each test asserts the safe behaviour; positives guard the false positives.
/// </summary>
public sealed class ReceiptAmountIntegrityRound2Tests
{
    private const string Verified = nameof(AiAmountAssociation.Verified);
    private const string Conflict = nameof(AiAmountAssociation.Conflict);
    private const decimal Price = .7m;

    private static decimal Row(int index) => .10m + .05m * index;

    private static AiReceiptEventRef Ev(string kind, string[] refs, string? amount, string? quantity = null, string? unitPrice = null)
        => new(kind, refs, amount, quantity, unitPrice, null, null);

    private static AiReceiptFactRef Total((string Description, string Price, string Amount) total)
        => new("Total", [total.Description, total.Price], total.Amount);

    // ---- MJ1: the own-row shortcut needs the claim's anchor on the amount's row ------------------------------------------------

    [Fact]
    public void An_amount_reached_through_a_secondary_box_on_another_articles_row_is_not_on_its_own_row()
    {
        var s = new Sheet();
        var first = s.Line("ARTICOLO ALFA", Row(0));
        var stranger = s.Line("ARTICOLO BETA", Row(1));
        var promo = s.Line("PROMO", Row(1), .45m);
        var price = s.Line("3,18", Row(1), Price);
        var amount = s.Money(price, "3,18");
        var total = s.Article("TOTALE", "3,18", Row(3));
        var value = s.Run([Total(total)], Ev("Item", [first, promo, price], amount));

        Assert.NotEqual(Verified, Assert.Single(value.Lines).AmountAssociation);
        var anomaly = Assert.Single(value.Anomalies!, item => item.Reason == ReceiptAnomalyReasons.UncitedTextOnAmountRow);
        Assert.Equal([stranger], anomaly.FragmentIds);
    }

    [Fact]
    public void An_amount_beside_the_claims_own_description_is_still_on_its_own_row()
    {
        var s = new Sheet();
        var description = s.Line("ARTICOLO ALFA", Row(0));
        var promo = s.Line("PROMO", Row(0), .45m);
        var price = s.Line("3,18", Row(0), Price);
        var amount = s.Money(price, "3,18");
        var total = s.Article("TOTALE", "3,18", Row(2));
        var value = s.Run([Total(total)], Ev("Item", [description, promo, price], amount));
        Assert.Equal(Verified, Assert.Single(value.Lines).AmountAssociation);
        Assert.Empty(value.Anomalies!);
    }

    // ---- MJ2: a row added by widening, with a text of its own, supplying only the amount --------------------------------------

    [Fact]
    public void A_widened_row_with_its_own_description_supplying_only_the_amount_is_never_verified()
    {
        var s = new Sheet();
        var first = s.Line("ARTICOLO ALFA", Row(0));
        var next = s.Line("ARTICOLO BETA 3,18", Row(1));
        var amount = s.Money(next, "3,18");
        var total = s.Article("TOTALE", "3,18", Row(3));
        var value = s.Run([Total(total)], Ev("Item", [first], amount));

        var line = Assert.Single(value.Lines);
        Assert.Contains(next, line.FragmentIds);
        Assert.NotEqual(Verified, line.AmountAssociation);
    }

    [Fact]
    public void A_widened_detail_row_supplying_quantity_and_unit_price_stays_verified()
    {
        var s = new Sheet();
        var first = s.Line("ARTICOLO ALFA", Row(0));
        var detail = s.Line("2 x 0,60 1,20", Row(1));
        var quantity = s.Token(detail, "2", "integer", 2m);
        var unitPrice = s.Money(detail, "0,60");
        var amount = s.Money(detail, "1,20");
        var total = s.Article("TOTALE", "1,20", Row(3));
        var value = s.Run([Total(total)], Ev("Item", [first], amount, quantity, unitPrice));

        var line = Assert.Single(value.Lines);
        Assert.Equal((Verified, "2", "0.60"), (line.AmountAssociation, line.Quantity, line.UnitPrice));
        Assert.Empty(value.Anomalies!);
    }

    // ---- mn2: the row-occupancy check holds for a claim citing only the amount's line, whatever that line prints ---------------

    [Fact]
    public void A_price_box_with_a_vat_letter_on_another_claims_row_is_a_conflict()
    {
        var s = new Sheet();
        var pane = s.Line("PANE", Row(0));
        var panePrice = s.Line("1,20 B", Row(0), Price);
        var paneAmount = s.Money(panePrice, "1,20");
        s.Line("LATTE", Row(1));
        var lattePrice = s.Line("0,99 B", Row(1), Price);
        var latteAmount = s.Money(lattePrice, "0,99");
        var total = s.Article("TOTALE", "2,19", Row(3));
        var value = s.Run([Total(total)], Ev("Item", [pane, lattePrice], latteAmount), Ev("Item", [panePrice], paneAmount));

        Assert.All(value.Lines, line => Assert.NotEqual(Verified, line.AmountAssociation));
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.AmountAssociationConflict &&
            anomaly.Reason == ReceiptSpatialRules.AmountOnForeignRow && anomaly.FragmentIds.Contains(panePrice));
    }

    [Fact]
    public void A_price_box_with_a_vat_letter_beside_an_uncited_description_is_unverified_and_reported()
    {
        var s = new Sheet();
        var pane = s.Line("PANE", Row(0));
        var panePrice = s.Line("1,20 B", Row(0), Price);
        var paneAmount = s.Money(panePrice, "1,20");
        var total = s.Article("TOTALE", "1,20", Row(2));
        var value = s.Run([Total(total)], Ev("Item", [panePrice], paneAmount));

        Assert.Equal(nameof(AiAmountAssociation.Unverified), Assert.Single(value.Lines).AmountAssociation);
        var anomaly = Assert.Single(value.Anomalies!, item => item.Reason == ReceiptAnomalyReasons.UncitedTextOnAmountRow);
        Assert.Equal([pane], anomaly.FragmentIds);
    }

    [Fact]
    public void A_full_row_cited_alone_with_nothing_else_on_its_row_stays_verified()
    {
        var s = new Sheet();
        var row = s.Line("PANE 1,20 B", Row(0));
        var amount = s.Money(row, "1,20");
        var total = s.Article("TOTALE", "1,20", Row(2));
        var value = s.Run([Total(total)], Ev("Item", [row], amount));
        Assert.Equal(Verified, Assert.Single(value.Lines).AmountAssociation);
        Assert.Empty(value.Anomalies!);
    }

    // ---- mn3: a description read as a Note on the row of a stacked amount (D5) ---------------------------------------------------

    [Fact]
    public void A_description_read_as_a_note_on_the_row_of_a_stacked_amount_is_reported()
    {
        var s = new Sheet();
        var first = s.Line("ARTICOLO ALFA", Row(0));
        var other = s.Line("ARTICOLO BETA", Row(1));
        var price = s.Line("3,18", Row(1), Price);
        var amount = s.Money(price, "3,18");
        var total = s.Article("TOTALE", "3,18", Row(3));
        var value = s.Run([Total(total)], Ev("Item", [first, price], amount), Ev("Note", [other], null));

        Assert.NotEqual(Verified, Assert.Single(value.Lines).AmountAssociation);
        var anomaly = Assert.Single(value.Anomalies!, item => item.Reason == ReceiptAnomalyReasons.EconomicRowAsNote);
        Assert.Contains(other, anomaly.FragmentIds);
        Assert.True(value.Coverage.Incomplete);
        Assert.Null(value.Lines[0].AnnotationFragmentIds);
    }

    [Fact]
    public void A_note_below_its_article_on_a_row_of_its_own_is_still_an_annotation()
    {
        var s = new Sheet();
        var article = s.Article("ARTICOLO ALFA", "2,50", Row(0));
        var note = s.Line("OFFERTA SPECIALE", Row(1));
        var total = s.Article("TOTALE", "2,50", Row(3));
        var value = s.Run([Total(total)], Ev("Item", [article.Description, article.Price], article.Amount), Ev("Note", [note], null));
        Assert.Empty(value.Anomalies!);
        Assert.Equal([note], value.Lines[0].AnnotationFragmentIds);
    }

    // ---- mn4: informational amounts cancelling out as a subset, beside an unrelated one ------------------------------------------

    [Fact]
    public void Informational_amounts_cancelling_out_as_a_subset_are_reported_and_the_unrelated_one_is_not()
    {
        var s = new Sheet();
        var article = s.Article("ARTICOLO ALFA", "2,50", Row(0));
        var gift = s.Article("OMAGGIO BETA", "1,00", Row(1));
        var second = s.Article("OMAGGIO GAMMA", "0,50", Row(2));
        var discount = s.Article("SCONTO OMAGGI", "1,50-", Row(3));
        var points = s.Article("PUNTI MATURATI", "12,00", Row(4));
        var total = s.Article("TOTALE", "2,50", Row(6));
        var value = s.Run([Total(total)], Ev("Item", [article.Description, article.Price], article.Amount),
            Ev("Info", [gift.Description, gift.Price], null), Ev("Info", [second.Description, second.Price], null),
            Ev("Info", [discount.Description, discount.Price], null), Ev("Info", [points.Description, points.Price], null));

        var absorbed = value.Anomalies!.Where(anomaly => anomaly.Reason == ReceiptAnomalyReasons.EconomicRowAsInfo)
            .Select(anomaly => anomaly.AmountText!).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["0,50", "1,00", "1,50-"], absorbed);
        Assert.True(value.Coverage.Incomplete);
    }

    [Fact]
    public void Informational_amounts_whose_subset_explains_the_gap_are_reported()
    {
        var s = new Sheet();
        var article = s.Article("ARTICOLO ALFA", "2,50", Row(0));
        var b = s.Article("ARTICOLO BETA", "1,00", Row(1));
        var c = s.Article("ARTICOLO GAMMA", "0,70", Row(2));
        var points = s.Article("PUNTI MATURATI", "12,00", Row(3));
        var total = s.Article("TOTALE", "4,20", Row(5));
        var value = s.Run([Total(total)], Ev("Item", [article.Description, article.Price], article.Amount),
            Ev("Info", [b.Description, b.Price], null), Ev("Info", [c.Description, c.Price], null),
            Ev("Info", [points.Description, points.Price], null));

        var absorbed = value.Anomalies!.Where(anomaly => anomaly.Reason == ReceiptAnomalyReasons.EconomicRowAsInfo)
            .Select(anomaly => anomaly.AmountText!).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["0,70", "1,00"], absorbed);
    }

    // ---- mn6: a position-less text far from the amount in print order --------------------------------------------------------------

    [Fact]
    public void A_header_without_a_box_does_not_demote_a_stacked_article_far_below_it()
    {
        var s = new Sheet();
        var header = s.Line("NEGOZIO DI PROVA", null);
        var article = s.Line("ARTICOLO ALFA", Row(0));
        var detail = s.Line("2 x 0,60", Row(1));
        s.Money(detail, "0,60");
        var detailPrice = s.Line("1,20", Row(1), Price);
        var detailAmount = s.Money(detailPrice, "1,20");
        var other = s.Line("ARTICOLO DELTA", Row(2));
        var otherPrice = s.Line("3,00", Row(3), Price);
        var otherAmount = s.Money(otherPrice, "3,00");
        var total = s.Article("TOTALE", "4,20", Row(5));
        var value = s.Run([Total(total), new("Merchant", [header], null)],
            Ev("Item", [article, detail, detailPrice], detailAmount), Ev("Item", [other, otherPrice], otherAmount));
        Assert.All(value.Lines, line => Assert.Equal(Verified, line.AmountAssociation));
    }

    [Fact]
    public void A_position_less_text_between_a_stacked_amount_and_its_description_still_demotes_it()
    {
        var s = new Sheet();
        var article = s.Line("ARTICOLO ALFA", Row(0));
        s.Line("ARTICOLO BETA", null);
        var price = s.Line("1,20", Row(1), Price);
        var amount = s.Money(price, "1,20");
        var total = s.Article("TOTALE", "1,20", Row(3));
        var value = s.Run([Total(total)], Ev("Item", [article, price], amount));
        Assert.NotEqual(Verified, Assert.Single(value.Lines).AmountAssociation);
    }

    // ---- mn1 (accepted risk until EVR3; client decision: never Verified on insufficient evidence) ---------------------------------

    [Fact]
    public void A_claim_citing_two_complete_article_rows_with_the_amount_on_the_second_is_kept_but_not_verified()
    {
        var s = new Sheet();
        var first = s.Line("ARTICOLO ALFA", Row(0));
        var second = s.Line("ARTICOLO BETA", Row(1));
        var price = s.Line("3,18", Row(1), Price);
        var amount = s.Money(price, "3,18");
        var total = s.Article("TOTALE", "3,18", Row(3));
        var value = s.Run([Total(total)], Ev("Item", [first, second, price], amount));
        // The amount's row opens with a description of its own (letters before any number), unlike a detail row ("2 x 0,60"):
        // the amount may be a second article's. Kept (never a conflict), at most Unverified (EVR3, risk A).
        Assert.Equal(nameof(AiAmountAssociation.Unverified), Assert.Single(value.Lines).AmountAssociation);
        Assert.Equal("3.18", value.Lines[0].LineAmount);
        Assert.NotEqual(Conflict, value.Lines[0].AmountAssociation);
    }
}

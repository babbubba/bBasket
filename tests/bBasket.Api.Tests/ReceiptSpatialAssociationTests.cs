using System.Globalization;
using System.Text;
using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using Xunit;
using Xunit.Abstractions;

namespace bBasket.Api.Tests;

/// <summary>
/// EV02 (ADR-36, rule spatial-v1): the amount of every accepted association is checked against the geometry, a missing amount or
/// total is recovered only from a verified position, an economic row read as a note is reported and receipt-interpret-v6 adds
/// compact spatial references without becoming the default. The evidence is built directly (as the canonical evidence of WP-A
/// will be: separate boxes for description and price columns, tokens with their cell). All content is invented: fictional
/// articles and amounts, no real receipt.
/// </summary>
public sealed class ReceiptSpatialAssociationTests(ITestOutputHelper output)
{
    private static readonly ReceiptSegmentGeometry Geometry = new(0, 0, 1000, 0, 1000, 1);

    // Printed rows 0.05 apart, boxes 0.02 high: well separated even with Estimated tolerance.
    private static decimal Row(int index) => .10m + .05m * index;
    private const decimal Description = .1m;
    private const decimal PriceColumn = .7m;

    /// <summary>Synthetic canonical evidence, line by line and token by token, in print order.</summary>
    private sealed class Sheet
    {
        private readonly Dictionary<string, EvidenceLine> lines = new(StringComparer.Ordinal);
        private readonly Dictionary<string, EvidenceToken> tokens = new(StringComparer.Ordinal);

        public string Line(string text, decimal? top, decimal x = Description, string quality = "Detected", decimal height = .02m,
            AiLayoutRole role = AiLayoutRole.Text, string[]? cells = null, AiEvidenceConflict[]? conflicts = null)
        {
            var id = $"L{lines.Count + 1}";
            lines.Add(id, new EvidenceLine(id, lines.Count + 1, text, top is { } y ? new AiBoundingBox(x, y, .3m, height) : null, quality,
                role, cells, Conflicts: conflicts));
            return id;
        }

        public string Token(string line, string printed, string form, decimal? value, int? cell = null)
        {
            var id = $"N{tokens.Count + 1}";
            tokens.Add(id, new EvidenceToken(id, line, printed, form, value, cell));
            return id;
        }

        public string Money(string line, string printed, int? cell = null)
        {
            var negative = printed.StartsWith('-') || printed.EndsWith('-');
            var value = decimal.Parse(printed.Trim('-').Replace(',', '.'), CultureInfo.InvariantCulture);
            return Token(line, printed, "money", negative ? -value : value, cell);
        }

        /// <summary>A description box and, on the same printed row, a separate price box (price column read apart).</summary>
        public (string Description, string Price, string Amount) Article(string text, string price, decimal? top, string quality = "Detected")
        {
            var description = Line(text, top, Description, quality);
            var priceLine = Line(price, top, PriceColumn, quality);
            return (description, priceLine, Money(priceLine, price));
        }

        public ReceiptEvidence Evidence => new(lines, tokens, false);

        public AiReceiptWireExtraction Run(AiReceiptFactRef[] facts, params AiReceiptEventRef[] events)
            => ReceiptReferenceAssembler.Assemble(Evidence, new AiReceiptReferences(facts, events), Geometry);
    }

    private static AiReceiptEventRef Item(string[] refs, string? amount, string? quantity = null, string? unitPrice = null)
        => new("Item", refs, amount, quantity, unitPrice, null, null);

    private static AiReceiptEventRef Event(string kind, string[] refs, string? amount, string? method = null)
        => new(kind, refs, amount, null, null, null, method);

    private static AiReceiptEventRef Note(string[] refs, string? parent) => new("Note", refs, null, null, null, null, null, parent);

    // ---- association of explicitly cited amounts -----------------------------------------------------------------------------------

    [Fact]
    public void Amounts_printed_on_the_row_of_their_article_are_verified()
    {
        var sheet = new Sheet();
        var a = sheet.Article("ARTICOLO ALFA", "2,50", Row(0));
        var b = sheet.Article("ARTICOLO BETA", "1,20", Row(1));
        var total = sheet.Article("TOTALE", "3,70", Row(3));
        var value = sheet.Run([new("Total", [total.Description, total.Price], total.Amount)],
            Item([a.Description, a.Price], a.Amount), Item([b.Description, b.Price], b.Amount));

        Assert.Equal(["2.50", "1.20"], value.Lines.Select(line => line.LineAmount));
        Assert.All(value.Lines, line => Assert.Equal(nameof(AiAmountAssociation.Verified), line.AmountAssociation));
        Assert.Equal("3.70", value.Document.Total);
        Assert.Empty(value.Anomalies!);
        Assert.DoesNotContain(ReceiptExtractionWarnings.AmountAssociationUnverified, value.Warnings);
        Assert.False(value.Coverage.Incomplete);
    }

    [Fact]
    public void Prices_rotated_by_one_row_are_conflicts_and_rejected_even_though_the_total_reconciles()
    {
        // D4: every description cites the price box of the next row (the last one the first price). The amounts still add up to the
        // printed total, so the ledger would reconcile: reconciling is not being right.
        var sheet = new Sheet();
        var a = sheet.Article("ARTICOLO ALFA", "2,50", Row(0));
        var b = sheet.Article("ARTICOLO BETA", "1,20", Row(1));
        var c = sheet.Article("ARTICOLO GAMMA", "3,30", Row(2));
        var total = sheet.Article("TOTALE", "7,00", Row(3));
        var value = sheet.Run([new("Total", [total.Description, total.Price], total.Amount)],
            Item([a.Description, b.Price], b.Amount), Item([b.Description, c.Price], c.Amount), Item([c.Description, a.Price], a.Amount));

        Assert.Equal(3, value.Lines.Count);
        Assert.All(value.Lines, line =>
        {
            Assert.Null(line.LineAmount);
            Assert.Equal(nameof(AiAmountAssociation.Conflict), line.AmountAssociation);
        });
        var conflicts = value.Anomalies!.Where(anomaly => anomaly.Code == ReceiptAnomalyCodes.AmountAssociationConflict).ToArray();
        Assert.Equal(3, conflicts.Length);
        Assert.All(conflicts, anomaly => Assert.Equal(ReceiptSpatialRules.AmountOnForeignRow, anomaly.Reason));
        Assert.Equal(new[] { "1,20", "2,50", "3,30" }, conflicts.Select(anomaly => anomaly.AmountText).Order());
        // The printed total itself is on its own row: kept, and the receipt is left for review.
        Assert.Equal("7.00", value.Document.Total);
        Assert.True(value.Coverage.Incomplete);
    }

    [Fact]
    public void Estimated_boxes_within_tolerance_are_unverified_never_verified_nor_conflicts()
    {
        // Rows of a multi-row region: Estimated boxes touching each other, price boxes shifted by 0.3 of their height.
        var sheet = new Sheet();
        string Price(string text, decimal top) => sheet.Line(text, top, PriceColumn, "Estimated");
        var descriptions = new[] { "ARTICOLO ALFA", "ARTICOLO BETA", "ARTICOLO GAMMA" }
            .Select((text, index) => sheet.Line(text, .10m + .02m * index, quality: "Estimated")).ToArray();
        var prices = new[] { "2,50", "1,20", "3,30" }.Select((text, index) => Price(text, .106m + .02m * index)).ToArray();
        var amounts = prices.Select((line, index) => sheet.Money(line, new[] { "2,50", "1,20", "3,30" }[index])).ToArray();

        var right = sheet.Run([], Enumerable.Range(0, 3).Select(index => Item([descriptions[index], prices[index]], amounts[index])).ToArray());
        Assert.Equal(["2.50", "1.20", "3.30"], right.Lines.Select(line => line.LineAmount));
        Assert.All(right.Lines, line => Assert.Equal(nameof(AiAmountAssociation.Unverified), line.AmountAssociation));
        Assert.Contains(ReceiptExtractionWarnings.AmountAssociationUnverified, right.Warnings);
        Assert.Empty(right.Anomalies!);

        // Rotated on the same uncertain rows: never a false conflict, never verified.
        var rotated = sheet.Run([], Enumerable.Range(0, 3).Select(index => Item([descriptions[index], prices[(index + 1) % 3]], amounts[(index + 1) % 3]))
            .ToArray());
        Assert.All(rotated.Lines, line => Assert.Equal(nameof(AiAmountAssociation.Unverified), line.AmountAssociation));
        Assert.DoesNotContain(rotated.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.AmountAssociationConflict);
    }

    [Fact]
    public void Without_boxes_every_association_is_unverified_even_on_a_single_printed_row()
    {
        // RECEIPT-EVIDENCE-PLAN §5: no box, no verification. A price read in the same line as its description is the transcriber's
        // pairing only: kept, never Verified, never a conflict.
        var sheet = new Sheet();
        var a = sheet.Article("ARTICOLO ALFA", "2,50", null);
        var row = sheet.Line("ARTICOLO BETA 1,20", null);
        var beta = sheet.Money(row, "1,20");
        var value = sheet.Run([], Item([a.Description, a.Price], a.Amount), Item([row], beta));

        Assert.Equal(["2.50", "1.20"], value.Lines.Select(line => line.LineAmount));
        Assert.All(value.Lines, line => Assert.Equal(nameof(AiAmountAssociation.Unverified), line.AmountAssociation));
        Assert.Contains(ReceiptExtractionWarnings.AmountAssociationUnverified, value.Warnings);
        Assert.Empty(value.Anomalies!);
    }

    [Fact]
    public void An_article_printed_on_two_rows_takes_the_amount_of_its_last_row_without_a_false_conflict()
    {
        var sheet = new Sheet();
        // Description over two rows, the price box beside the second one.
        var first = sheet.Line("ARTICOLO LUNGO", Row(0));
        var second = sheet.Article("DESCRIZIONE SECONDA RIGA", "5,00", Row(1));
        // Description alone, its amount stacked on the row below in the price column.
        var stackedDescription = sheet.Line("ARTICOLO DELTA", Row(2));
        var stackedPrice = sheet.Line("3,00", Row(3), PriceColumn);
        var stackedAmount = sheet.Money(stackedPrice, "3,00");
        var next = sheet.Article("ARTICOLO EPSILON", "1,00", Row(4));
        var value = sheet.Run([], Item([first, second.Description, second.Price], second.Amount),
            Item([stackedDescription, stackedPrice], stackedAmount), Item([next.Description, next.Price], next.Amount));

        Assert.Equal(["5.00", "3.00", "1.00"], value.Lines.Select(line => line.LineAmount));
        // EVR3 (risk A, client decision): a description over two rows is indistinguishable from two complete article rows with the
        // amount on the second: kept, never a conflict, but not Verified. The stacked amount under a single description stays Verified.
        Assert.Equal([nameof(AiAmountAssociation.Unverified), nameof(AiAmountAssociation.Verified), nameof(AiAmountAssociation.Verified)],
            value.Lines.Select(line => line.AmountAssociation));
        Assert.Empty(value.Anomalies!);
    }

    [Fact]
    public void An_amount_beyond_another_articles_row_is_a_conflict()
    {
        var sheet = new Sheet();
        var lonely = sheet.Line("ARTICOLO DELTA", Row(0));
        var middle = sheet.Article("ARTICOLO EPSILON", "1,00", Row(1));
        var far = sheet.Line("3,00", Row(2), PriceColumn);
        var farAmount = sheet.Money(far, "3,00");
        var value = sheet.Run([], Item([lonely, far], farAmount), Item([middle.Description, middle.Price], middle.Amount));

        Assert.Equal([null, "1.00"], value.Lines.Select(line => line.LineAmount));
        Assert.Equal([nameof(AiAmountAssociation.Conflict), nameof(AiAmountAssociation.Verified)], value.Lines.Select(line => line.AmountAssociation));
        var conflict = Assert.Single(value.Anomalies!);
        Assert.Equal((ReceiptAnomalyCodes.AmountAssociationConflict, ReceiptSpatialRules.AmountBeyondForeignRow, "3,00"),
            (conflict.Code, conflict.Reason, conflict.AmountText));
    }

    [Fact]
    public void Amounts_in_crossed_vertical_order_are_both_conflicts()
    {
        // Two articles, each with its amount stacked below it; the interpreter swaps them.
        var sheet = new Sheet();
        var alfa = sheet.Line("ARTICOLO ALFA", Row(0));
        var alfaPrice = sheet.Line("2,50", Row(1), PriceColumn);
        var alfaAmount = sheet.Money(alfaPrice, "2,50");
        var beta = sheet.Line("ARTICOLO BETA", Row(2));
        var betaPrice = sheet.Line("1,20", Row(3), PriceColumn);
        var betaAmount = sheet.Money(betaPrice, "1,20");
        var value = sheet.Run([], Item([alfa, betaPrice], betaAmount), Item([beta, alfaPrice], alfaAmount));

        Assert.All(value.Lines, line => Assert.Null(line.LineAmount));
        Assert.Equal([ReceiptSpatialRules.AmountBeyondForeignRow, ReceiptSpatialRules.CrossedAmountOrder],
            value.Anomalies!.Where(anomaly => anomaly.Code == ReceiptAnomalyCodes.AmountAssociationConflict).Select(anomaly => anomaly.Reason));
    }

    [Fact]
    public void Quantity_and_unit_price_on_the_row_above_are_kept_and_on_another_articles_row_are_dropped_alone()
    {
        var sheet = new Sheet();
        var quantityRow = sheet.Line("2 x 1,50", Row(0));
        var quantity = sheet.Token(quantityRow, "2", "integer", 2m);
        var unitPrice = sheet.Money(quantityRow, "1,50");
        var article = sheet.Article("ARTICOLO QUANTITA", "3,00", Row(1));
        var kept = sheet.Run([], Item([quantityRow, article.Description, article.Price], article.Amount, quantity, unitPrice));
        var line = Assert.Single(kept.Lines);
        Assert.Equal(("2", "1.50", "3.00", nameof(AiAmountAssociation.Verified)), (line.Quantity, line.UnitPrice, line.LineAmount, line.AmountAssociation));
        Assert.Empty(kept.Anomalies!);

        // The quantity row printed beside another article (on its row): the quantity and unit price are dropped, the amount stays.
        var other = new Sheet();
        var first = other.Article("ARTICOLO PRIMO", "4,00", Row(0));
        var foreign = other.Line("2 X 1,50", Row(0), .45m);
        var foreignQuantity = other.Token(foreign, "2", "integer", 2m);
        var foreignUnit = other.Money(foreign, "1,50");
        var second = other.Article("ARTICOLO SECONDO", "3,00", Row(2));
        var dropped = other.Run([], Item([first.Description, first.Price], first.Amount),
            Item([second.Description, second.Price, foreign], second.Amount, foreignQuantity, foreignUnit));
        Assert.Equal(("3.00", (string?)null, (string?)null), (dropped.Lines[1].LineAmount, dropped.Lines[1].Quantity, dropped.Lines[1].UnitPrice));
        // A line that lost a field to the spatial check is not confirmed as a whole.
        Assert.Equal(nameof(AiAmountAssociation.Unverified), dropped.Lines[1].AmountAssociation);
        Assert.Equal(["Item.Quantity", "Item.UnitPrice"], dropped.Anomalies!.Select(anomaly => anomaly.EventKind));
        Assert.All(dropped.Anomalies!, anomaly =>
            Assert.Equal((ReceiptAnomalyCodes.DroppedField, ReceiptAnomalyReasons.SpatialConflict), (anomaly.Code, anomaly.Reason)));
    }

    [Fact]
    public void A_vat_rate_taken_from_another_articles_row_is_dropped_and_that_row_leaves_the_line()
    {
        // Full-text rows (description, rate and price in one box). The rate of the first row is misread ("1O%"), so the interpreter
        // names the rate token of the second article's row for it and cites that row too.
        var sheet = new Sheet();
        var first = sheet.Line("ARTICOLO ALFA 1O% 2,50", Row(0), .1m);
        var firstAmount = sheet.Money(first, "2,50");
        var second = sheet.Line("ARTICOLO BETA 10% 1,20", Row(1), .1m);
        var secondRate = sheet.Token(second, "10%", "rate", 10m);
        var secondAmount = sheet.Money(second, "1,20");
        var value = sheet.Run([],
            new AiReceiptEventRef("Item", [first, second], firstAmount, null, null, secondRate, null),
            Item([second], secondAmount));

        Assert.Equal(2, value.Lines.Count);
        Assert.Equal([first], value.Lines[0].FragmentIds);
        Assert.Equal(("ARTICOLO ALFA 1O% 2,50", "2.50", (decimal?)null), (value.Lines[0].RawText, value.Lines[0].LineAmount, value.Lines[0].VatRate));
        Assert.Equal(nameof(AiAmountAssociation.Unverified), value.Lines[0].AmountAssociation);
        Assert.Equal(("1.20", nameof(AiAmountAssociation.Verified)), (value.Lines[1].LineAmount, value.Lines[1].AmountAssociation));
        var anomaly = Assert.Single(value.Anomalies!);
        Assert.Equal((ReceiptAnomalyCodes.DroppedField, "Item.VatRate", ReceiptAnomalyReasons.SpatialConflict),
            (anomaly.Code, anomaly.EventKind, anomaly.Reason));
    }

    [Fact]
    public void A_row_whose_named_amount_is_another_rows_is_flagged_not_given_its_own_rows_price()
    {
        // The transcriber paired every price with the wrong row (the price box of ALFA reads BETA's printed price). The interpreter
        // cites ALFA's description only and names the price token of the row below: the price on ALFA's row has another value,
        // so nothing is recovered from it; the line stays without amount and is reported.
        var sheet = new Sheet();
        var a = sheet.Article("ARTICOLO ALFA", "1,20", Row(0));
        var b = sheet.Article("ARTICOLO BETA", "2,50", Row(1));
        var value = sheet.Run([], Item([a.Description], b.Amount), Item([b.Description], null));

        Assert.Null(value.Lines[0].LineAmount);
        Assert.Equal(nameof(AiAmountAssociation.Unverified), value.Lines[0].AmountAssociation);
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.UnreadAmount);
    }

    // ---- recovery of a missing amount or total ------------------------------------------------------------------------------------

    [Fact]
    public void A_null_amount_is_recovered_from_the_single_amount_of_its_verified_visual_row()
    {
        var sheet = new Sheet();
        var a = sheet.Article("ARTICOLO ALFA", "2,50", Row(0));
        var b = sheet.Article("ARTICOLO BETA", "1,20", Row(1));
        var value = sheet.Run([], Item([a.Description], null), Item([b.Description, b.Price], b.Amount));

        Assert.Equal(["2.50", "1.20"], value.Lines.Select(line => line.LineAmount));
        Assert.Equal([a.Description, a.Price], value.Lines[0].FragmentIds);
        Assert.Equal(nameof(AiAmountAssociation.Verified), value.Lines[0].AmountAssociation);
        Assert.Contains(ReceiptExtractionWarnings.AmountFromVisualRow, value.Warnings);
        Assert.Empty(value.Anomalies!);
    }

    [Fact]
    public void A_null_amount_on_an_uncertain_row_is_not_recovered()
    {
        var sheet = new Sheet();
        var description = sheet.Line("ARTICOLO ALFA", .10m, quality: "Estimated");
        var price = sheet.Line("2,50", .115m, PriceColumn, "Estimated");
        sheet.Money(price, "2,50");
        var value = sheet.Run([], Item([description], null));

        Assert.Null(Assert.Single(value.Lines).LineAmount);
        Assert.DoesNotContain(ReceiptExtractionWarnings.AmountFromVisualRow, value.Warnings);
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.UnreadAmount);
        Assert.Contains(value.Anomalies!, anomaly => anomaly.Code == ReceiptAnomalyCodes.UncoveredAmount && anomaly.FragmentIds.Contains(price));
    }

    [Fact]
    public void A_total_cited_by_its_label_only_takes_the_amount_of_the_verified_row_with_a_warning()
    {
        var sheet = new Sheet();
        var a = sheet.Article("ARTICOLO ALFA", "4,00", Row(0));
        var total = sheet.Article("TOTALE", "4,00", Row(2));
        var value = sheet.Run([new("Total", [total.Description], null)], Item([a.Description, a.Price], a.Amount));

        Assert.Equal("4.00", value.Document.Total);
        Assert.Equal(total.Price, value.Document.Evidence.Total);
        Assert.Contains(ReceiptExtractionWarnings.AmountFromVisualRow, value.Warnings);
        Assert.DoesNotContain("MissingFact:Total", value.Warnings);
        Assert.Empty(value.Anomalies!);
    }

    [Fact]
    public void A_total_naming_its_amount_beside_the_cited_label_is_widened_and_verified()
    {
        var sheet = new Sheet();
        var a = sheet.Article("ARTICOLO ALFA", "4,00", Row(0));
        var total = sheet.Article("TOTALE", "4,00", Row(2));
        var value = sheet.Run([new("Total", [total.Description], total.Amount)], Item([a.Description, a.Price], a.Amount));

        Assert.Equal("4.00", value.Document.Total);
        Assert.Contains("WidenedReference", value.Warnings);
        Assert.DoesNotContain(ReceiptExtractionWarnings.AmountAssociationUnverified, value.Warnings);
        Assert.Empty(value.Anomalies!);
    }

    [Fact]
    public void A_total_label_whose_amount_box_is_on_an_uncertain_row_stays_missing_and_is_reported()
    {
        var sheet = new Sheet();
        var a = sheet.Article("ARTICOLO ALFA", "4,00", Row(0));
        var label = sheet.Line("TOTALE", Row(2));
        var amount = sheet.Line("4,00", Row(2) + .015m, PriceColumn, "Estimated");
        sheet.Money(amount, "4,00");
        var value = sheet.Run([new("Total", [label], null)], Item([a.Description, a.Price], a.Amount));

        Assert.Null(value.Document.Total);
        Assert.Contains("MissingFact:Total", value.Warnings);
        var dropped = Assert.Single(value.Anomalies!, anomaly => anomaly.EventKind == "Total");
        Assert.Equal((ReceiptAnomalyCodes.DroppedField, "MissingToken"), (dropped.Code, dropped.Reason));
    }

    [Fact]
    public void Without_boxes_a_total_is_recovered_only_from_the_next_row_printing_nothing_but_its_amount()
    {
        var plain = new Sheet();
        var item = plain.Line("ARTICOLO ALFA 4,00", null);
        var itemAmount = plain.Money(item, "4,00");
        var label = plain.Line("TOTALE EURO", null);
        plain.Token(label, "EURO", "currency", null);
        var amount = plain.Line("4,00 €", null);
        plain.Money(amount, "4,00");
        plain.Token(amount, "€", "currency", null);
        var value = plain.Run([new("Total", [label], null)], Item([item], itemAmount));
        Assert.Equal("4.00", value.Document.Total);
        Assert.Contains(ReceiptExtractionWarnings.TotalFromAdjacentRow, value.Warnings);
        // No position at all: the association itself stays unverified.
        Assert.Contains(ReceiptExtractionWarnings.AmountAssociationUnverified, value.Warnings);
        Assert.Empty(value.Anomalies!);

        var labelled = new Sheet();
        var other = labelled.Line("ARTICOLO ALFA 4,00", null);
        var otherAmount = labelled.Money(other, "4,00");
        var totalLabel = labelled.Line("TOTALE", null);
        var payment = labelled.Line("CONTANTI 4,00", null);
        labelled.Money(payment, "4,00");
        var refused = labelled.Run([new("Total", [totalLabel], null)], Item([other], otherAmount));
        Assert.Null(refused.Document.Total);
        Assert.Contains(refused.Anomalies!, anomaly => anomaly is { Code: ReceiptAnomalyCodes.DroppedField, EventKind: "Total" });
    }

    [Fact]
    public void A_tender_cited_by_its_label_only_takes_the_amount_of_its_verified_row()
    {
        var sheet = new Sheet();
        var a = sheet.Article("ARTICOLO ALFA", "10,00", Row(0));
        var cash = sheet.Article("CONTANTI", "10,00", Row(2));
        var value = sheet.Run([], Item([a.Description, a.Price], a.Amount), Event("Tendered", [cash.Description], null));

        var payment = Assert.Single(value.Payments);
        Assert.Equal(("Cash", "10.00", "10.00"), (payment.Method, payment.Amount, payment.Tendered));
        Assert.Contains(ReceiptExtractionWarnings.AmountFromVisualRow, value.Warnings);
        Assert.Empty(value.Anomalies!);
    }

    // ---- notes and reading conflicts ----------------------------------------------------------------------------------------------

    [Fact]
    public void A_discount_read_as_a_note_with_its_amount_in_a_separate_box_is_an_anomaly_never_an_annotation()
    {
        var sheet = new Sheet();
        var a = sheet.Article("ARTICOLO ALFA", "2,50", Row(0));
        var discount = sheet.Article("SCONTO FEDELTA", "0,50-", Row(1));
        var value = sheet.Run([], Item([a.Description, a.Price], a.Amount), Note([discount.Description], a.Description));

        Assert.Null(Assert.Single(value.Lines).AnnotationFragmentIds);
        var anomaly = Assert.Single(value.Anomalies!);
        Assert.Equal((ReceiptAnomalyCodes.UncoveredAmount, "Note", ReceiptAnomalyReasons.EconomicRowAsNote, "0,50-"),
            (anomaly.Code, anomaly.EventKind, anomaly.Reason, anomaly.AmountText));
        Assert.Equal([discount.Description, discount.Price], anomaly.FragmentIds);
        Assert.True(value.Coverage.Incomplete);
    }

    [Fact]
    public void A_table_row_read_as_a_note_with_figures_beyond_its_description_cell_is_an_anomaly()
    {
        var sheet = new Sheet();
        var a = sheet.Article("ARTICOLO ALFA", "2,50", Row(0));
        var promo = sheet.Line("PROMOZIONE 10%", Row(1), role: AiLayoutRole.TableRow, cells: ["PROMOZIONE", "10%", ""]);
        sheet.Token(promo, "10%", "rate", 10m, cell: 1);
        var value = sheet.Run([], Item([a.Description, a.Price], a.Amount), Note([promo], a.Description));

        Assert.Null(Assert.Single(value.Lines).AnnotationFragmentIds);
        var anomaly = Assert.Single(value.Anomalies!);
        Assert.Equal((ReceiptAnomalyCodes.UncoveredAmount, ReceiptAnomalyReasons.EconomicRowAsNote), (anomaly.Code, anomaly.Reason));
    }

    [Fact]
    public void A_plain_annotation_beside_no_amount_is_still_attached()
    {
        var sheet = new Sheet();
        var a = sheet.Article("ARTICOLO ALFA", "2,50", Row(0));
        var offer = sheet.Line("Offerta generica", Row(1));
        var value = sheet.Run([], Item([a.Description, a.Price], a.Amount), Note([offer], a.Description));

        Assert.Equal([offer], Assert.Single(value.Lines).AnnotationFragmentIds);
        Assert.Empty(value.Anomalies!);
    }

    [Fact]
    public void Reading_conflicts_of_a_row_become_anomalies_or_warnings()
    {
        var sheet = new Sheet();
        var economic = sheet.Line("ARTICOLO ALFA 2,50", Row(0),
            conflicts: [new AiEvidenceConflict(AiEvidenceConflictCodes.TileEconomicDisagreement, "ARTICOLO ALFA 2,60")]);
        var amount = sheet.Money(economic, "2,50");
        var reread = sheet.Line("ARTICOLO BETA 1,20", Row(1),
            conflicts: [new AiEvidenceConflict(AiEvidenceConflictCodes.TileReadDisagreement, "ARTICOLO BETA 1,20 X")]);
        var beta = sheet.Money(reread, "1,20");
        var value = sheet.Run([], Item([economic], amount), Item([reread], beta));

        var anomaly = Assert.Single(value.Anomalies!);
        Assert.Equal((ReceiptAnomalyCodes.TileMergeConflict, AiEvidenceConflictCodes.TileEconomicDisagreement, "2,50"),
            (anomaly.Code, anomaly.Reason, anomaly.AmountText));
        Assert.Contains(ReceiptExtractionWarnings.TileReadDisagreement, value.Warnings);
        Assert.True(value.Coverage.Incomplete);
    }

    // ---- rule constants and visual rows -------------------------------------------------------------------------------------------

    [Fact]
    public void Spatial_v2_tolerances_follow_the_box_quality()
    {
        // EVR1: spatial-v2 recalibrates Detected from 0.25 to 0.15 (see ReceiptSpatialCalibrationTests).
        Assert.Equal("spatial-v2", ReceiptSpatialRules.Version);
        Assert.Equal((.10m, .15m, .50m, .50m), (ReceiptSpatialRules.Tolerance("Refined"), ReceiptSpatialRules.Tolerance("Detected"),
            ReceiptSpatialRules.Tolerance("Estimated"), ReceiptSpatialRules.Tolerance(null)));
        // The same offset (0.3 of the height) is surely one row for refined boxes and uncertain for estimated ones.
        EvidenceLine Box(string id, decimal top, string quality) => new(id, 1, id, new AiBoundingBox(0, top, 1, .02m), quality);
        Assert.True(ReceiptSpatialRules.SameRow(Box("L1", .10m, "Refined"), Box("L2", .106m, "Refined")));
        Assert.Null(ReceiptSpatialRules.SameRow(Box("L1", .10m, "Estimated"), Box("L2", .106m, "Estimated")));
        Assert.False(ReceiptSpatialRules.SameRow(Box("L1", .10m, "Detected"), Box("L2", .15m, "Detected")));
        Assert.Null(ReceiptSpatialRules.SameRow(Box("L1", .10m, "Detected"), new EvidenceLine("L2", 2, "x", null)));
    }

    // ---- receipt-interpret-v6 ----------------------------------------------------------------------------------------------------

    [Fact]
    public void Interpreter_v6_exists_with_the_v5_answer_schema_but_is_not_the_default()
    {
        Assert.Equal("receipt-interpret-v5", AiContracts.Receipt.Version);
        Assert.Equal("receipt-interpret-v5", AiContracts.VersionFor(AiSpecialist.ReceiptExtractor));
        Assert.Equal("receipt-interpret-v6", AiContracts.ReceiptV6.Version);
        Assert.Equal(AiContracts.Receipt.Schema.GetRawText(), AiContracts.ReceiptV6.Schema.GetRawText());
        Assert.StartsWith(AiContracts.Receipt.Instructions, AiContracts.ReceiptV6.Instructions, StringComparison.Ordinal);
        Assert.Contains("An amount belongs to the article printed on the same row", AiContracts.ReceiptV6.Instructions, StringComparison.Ordinal);
        Assert.Equal(AiSpecialist.ReceiptExtractor, AiContracts.ReceiptV6.Specialist);
    }

    [Fact]
    public void Prompt_v6_adds_visual_rows_and_cells_and_keeps_every_v5_id_and_token()
    {
        var sheet = new Sheet();
        var a = sheet.Article("ARTICOLO ALFA", "2,50", Row(0));
        var table = sheet.Line("ARTICOLO BETA 1,20", Row(1), role: AiLayoutRole.TableRow, cells: ["ARTICOLO BETA", "1,20"]);
        sheet.Money(table, "1,20", cell: 1);
        var uncertain = sheet.Line("ARTICOLO GAMMA", Row(2), quality: "Estimated");
        var touching = sheet.Line("3,30", Row(2) + .012m, PriceColumn, "Estimated");
        sheet.Money(touching, "3,30");
        var unknown = sheet.Line("TOTALE", null);
        var evidence = sheet.Evidence;

        Assert.Equal(ReceiptReferenceAssembler.Prompt(evidence), ReceiptReferenceAssembler.Prompt(evidence, AiContracts.Receipt.Version));
        using var v6 = JsonDocument.Parse(ReceiptReferenceAssembler.Prompt(evidence, AiContracts.ReceiptV6.Version));
        var rows = v6.RootElement.EnumerateArray().ToDictionary(item => item.GetProperty("id").GetString()!);
        string? RowOf(string id) => rows[id].TryGetProperty("row", out var row) ? row.GetString() : null;
        Assert.Equal("R1", RowOf(a.Description));
        Assert.Equal("R1", RowOf(a.Price));
        Assert.Equal("R2", RowOf(table));
        Assert.Null(RowOf(uncertain));
        Assert.Null(RowOf(touching));
        Assert.Null(RowOf(unknown));
        Assert.Equal(1, rows[table].GetProperty("tokens")[0].GetProperty("cell").GetInt32());
        Assert.False(rows[a.Price].GetProperty("tokens")[0].TryGetProperty("cell", out _));

        // Same fragments, same texts, same tokens as v5: only row and cell are added.
        using var v5 = JsonDocument.Parse(ReceiptReferenceAssembler.Prompt(evidence));
        static string Strip(JsonElement fragment) => JsonSerializer.Serialize(new
        {
            id = fragment.GetProperty("id").GetString(),
            text = fragment.GetProperty("text").GetString(),
            tokens = fragment.GetProperty("tokens").EnumerateArray().Select(token => (token.GetProperty("id").GetString(),
                token.GetProperty("printed").GetString(), token.GetProperty("form").GetString())).ToArray(),
        });
        Assert.Equal(v5.RootElement.EnumerateArray().Select(Strip), v6.RootElement.EnumerateArray().Select(Strip));
    }

    [Fact]
    public void Prompt_v6_on_the_native_path_keeps_the_v5_ids_and_tokens()
    {
        var evidence = ReceiptReferenceAssembler.Prepare(ReceiptLayoutReader.Parse("""
            image_index=0 text [100, 100, 900, 220]
            ARTICOLO ALFA 1,20
            ARTICOLO BETA 2,40

            image_index=0 text [100, 300, 300, 320]
            TOTALE

            image_index=0 text [700, 300, 900, 320]
            3,60
            """).Value!)!;
        using var v5 = JsonDocument.Parse(ReceiptReferenceAssembler.Prompt(evidence));
        using var v6 = JsonDocument.Parse(ReceiptReferenceAssembler.PromptV6(evidence));
        Assert.Equal(v5.RootElement.EnumerateArray().Select(item => (item.GetProperty("id").GetString(), item.GetProperty("text").GetString(),
                item.GetProperty("tokens").GetRawText())),
            v6.RootElement.EnumerateArray().Select(item => (item.GetProperty("id").GetString(), item.GetProperty("text").GetString(),
                item.GetProperty("tokens").GetRawText())));
        // The label and its amount (two detected boxes on one printed line) share a visual row.
        var rows = v6.RootElement.EnumerateArray().Select(item => item.TryGetProperty("row", out var row) ? row.GetString() : null).ToArray();
        Assert.NotNull(rows[2]);
        Assert.Equal(rows[2], rows[3]);
    }

    [Fact]
    public void Prompt_v6_size_for_400_rows_is_measured_against_the_harness_limit()
    {
        var sheet = new Sheet();
        for (var index = 0; index < 200; index++)
        {
            var top = .01m + index * .0049m;
            var description = sheet.Line($"ARTICOLO {index:000}", top, height: .004m);
            sheet.Token(description, $"{index:000}", "integer", index);
            var price = sheet.Line($"{index % 9 + 1},{index % 100:00}", top, PriceColumn, height: .004m);
            sheet.Money(price, $"{index % 9 + 1},{index % 100:00}");
        }
        var evidence = sheet.Evidence;
        var v5 = Encoding.UTF8.GetByteCount(ReceiptReferenceAssembler.Prompt(evidence));
        var v6 = Encoding.UTF8.GetByteCount(ReceiptReferenceAssembler.PromptV6(evidence));
        output.WriteLine($"400 fragments, 400 tokens: v5 {v5} bytes, v6 {v6} bytes, limit {AiHarness.MaxPromptBytes}");
        Assert.True(v6 > v5);
        // The spatial references stay compact: no coordinates, at most ~15 bytes per fragment over v5.
        Assert.True(v6 - v5 <= 400 * 15, $"v6 adds {v6 - v5} bytes");
    }
}

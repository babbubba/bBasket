using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Resolution;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>X3: the identity text of a draft line (line-text-v2), its identity hash and the legacy compatibility of stored resolutions.</summary>
public sealed class ReceiptLineTextTests
{
    private static ReceiptLineVersion Line(string raw, decimal? amount = null, decimal? unitPrice = null, decimal? vat = null,
        string? manual = null, string? code = null, decimal? manualAmount = null)
        => new()
        {
            Id = Guid.NewGuid(), LineIdentityId = Guid.NewGuid(), RawText = raw, PrintedAmount = amount, PrintedUnitPrice = unitPrice,
            VatRate = vat, ManualDescription = manual, PrintedCode = code, ManualLineAmount = manualAmount, Kind = ReceiptLineKind.Product
        };

    // A: the economic tail goes, the identity stays.
    [Theory]
    [InlineData("BARRETTA PROTEIN 33_LOW 10,0% 1,49", 1.49, "BARRETTA PROTEIN 33_LOW")]
    [InlineData("COCA COLA ZERO 1,49 A", 1.49, "COCA COLA ZERO")]
    [InlineData("COCA COLA ZERO 1,49 22% A", 1.49, "COCA COLA ZERO")]
    [InlineData("COCA COLA ZERO *,** A", null, "COCA COLA ZERO")]
    // Live DPiù receipt: the amount is cut after the separator and the VAT rate precedes it.
    [InlineData("COCA COLA ZERO LATTINA 22,0% 0,", null, "COCA COLA ZERO LATTINA")]
    [InlineData("COCA COLA ZERO LATTINA 22,0% ,99", null, "COCA COLA ZERO LATTINA")]
    [InlineData("ACQUA NATURALE 1,5", null, "ACQUA NATURALE 1,5")]
    [InlineData("COCA COLA ZERO 1,49 *", 1.49, "COCA COLA ZERO")]
    [InlineData("COCA COLA ZERO 1,49 EUR", 1.49, "COCA COLA ZERO")]
    [InlineData("CAFFE 100% ARABICA 3,99", 3.99, "CAFFE 100% ARABICA")]
    [InlineData("YOGURT 0% GRASSI 1,10 B", 1.10, "YOGURT 0% GRASSI")]
    [InlineData("PASTA 500 G 1,29", 1.29, "PASTA 500 G")]
    [InlineData("PASTA 400 G 1,29 4,00%", 1.29, "PASTA 400 G")]
    [InlineData("YOGURT 6X125 G 2,40 22%", 2.40, "YOGURT 6X125 G")]
    [InlineData("ACQUA 0,33 L *,** A", null, "ACQUA 0,33 L")]
    [InlineData("COCA COLA 2 x 0,99 1,98", 1.98, "COCA COLA")]
    [InlineData("PANE 4% 1,20", 1.20, "PANE")]
    [InlineData("LATTE PARZ 4%", null, "LATTE PARZ 4%")]
    [InlineData("VITAMINA C", null, "VITAMINA C")]
    [InlineData("SUCCO ACE 1 L", null, "SUCCO ACE 1 L")]
    public void The_printed_description_loses_only_its_economic_tail(string raw, double? amount, string expected)
        => Assert.Equal(expected, ReceiptLineText.PrintedDescription(Line(raw, amount is null ? null : (decimal)amount)));

    [Fact]
    public void An_amount_equal_to_the_line_unit_price_goes_even_with_three_decimals()
        => Assert.Equal("FORMAGGIO 0,350 KG", ReceiptLineText.PrintedDescription(Line("FORMAGGIO 0,350 KG 12,990 4,55", 4.55m, 12.99m)));

    [Fact]
    public void A_multi_row_article_keeps_its_descriptive_rows_and_drops_quantity_and_price_rows()
    {
        var line = Line("COCA COLA ZERO\n2 x 1,49 2,98", 2.98m);
        Assert.Equal("COCA COLA ZERO", ReceiptLineText.PrintedDescription(line));
        Assert.Equal("COCA COLA ZERO 2 x 1,49 2,98", line.RawText!.Replace('\n', ' '));
    }

    [Fact]
    public void The_identity_hash_ignores_prices_vat_case_and_punctuation_but_not_the_product_text_or_code()
    {
        var baseline = ReceiptLineText.IdentityHash(Line("COCA COLA ZERO 1,49 A", 1.49m));
        Assert.Equal(baseline, ReceiptLineText.IdentityHash(Line("COCA COLA ZERO 1,59 B", 1.59m)));
        Assert.Equal(baseline, ReceiptLineText.IdentityHash(Line("coca-cola zero 2,10 22%", 2.10m)));
        Assert.Equal(baseline, ReceiptLineText.IdentityHash(Line("COCA COLA ZERO 1,49 A", 1.49m, manualAmount: 1.19m)));
        Assert.NotEqual(baseline, ReceiptLineText.IdentityHash(Line("COCA COLA LIGHT 1,49 A", 1.49m)));
        Assert.NotEqual(baseline, ReceiptLineText.IdentityHash(Line("COCA COLA ZERO 1,49 A", 1.49m, code: "8001")));
        Assert.Equal(16, baseline.Length);
    }

    [Fact]
    public void An_edit_that_only_cleans_the_tail_keeps_the_identity_and_a_changed_product_text_does_not()
    {
        var printed = Line("BARRETTA PROTEIN 33_LOW 10,0% 1,49", 1.49m);
        var entry = Entry(printed);
        Assert.True(ReceiptLineText.Matches(entry, printed));
        Assert.False(ReceiptLineText.IsEdited(printed));

        var cleaned = Line(printed.RawText!, 1.49m, manual: "BARRETTA PROTEIN 33_LOW");
        Assert.True(ReceiptLineText.IsEdited(cleaned));
        Assert.True(ReceiptLineText.Matches(entry, cleaned));

        var corrected = Line(printed.RawText!, 1.49m, manual: printed.RawText, manualAmount: 1.39m);
        Assert.False(ReceiptLineText.IsEdited(corrected));
        Assert.True(ReceiptLineText.Matches(entry, corrected));

        var other = Line(printed.RawText!, 1.49m, manual: "BARRETTA PROTEIN 33_HIGH 10,0% 1,49");
        Assert.False(ReceiptLineText.Matches(entry, other));
    }

    [Fact]
    public void Coca_Cola_Zero_to_Light_discards_the_resolution()
    {
        var zero = Line("COCA COLA ZERO 1,49 A", 1.49m);
        var entry = Entry(zero);
        var light = Line("COCA COLA ZERO 1,49 A", 1.49m, manual: "COCA COLA LIGHT 1,49 A");
        Assert.False(ReceiptLineText.Matches(entry, light));
    }

    [Fact]
    public void Resolutions_written_before_the_identity_hash_stay_valid_for_the_text_they_were_computed_for()
    {
        var printed = Line("COCA COLA ZERO 1,49 A", 1.49m);
        var legacy = Entry(printed) with { IdentityHash = null, TextHash = ReceiptLineText.Hash(printed) };
        // JSON of an entry stored before X3 has no identityHash at all.
        var json = JsonSerializer.Serialize(legacy, JsonSerializerOptions.Web).Replace(",\"identityHash\":null", "", StringComparison.Ordinal);
        Assert.DoesNotContain("identityHash", json, StringComparison.Ordinal);
        var read = JsonSerializer.Deserialize<ReceiptLineResolution>(json, JsonSerializerOptions.Web)!;
        Assert.Null(read.IdentityHash);

        Assert.True(ReceiptLineText.Matches(read, printed));
        // The owner saved an amount correction (a display text equal to the printed one) or cleaned the price tail: still valid.
        Assert.True(ReceiptLineText.Matches(read, Line(printed.RawText!, 1.49m, manual: printed.RawText, manualAmount: 1.19m)));
        Assert.True(ReceiptLineText.Matches(read, Line(printed.RawText!, 1.49m, manual: "COCA COLA ZERO")));
        // A product change is not.
        Assert.False(ReceiptLineText.Matches(read, Line(printed.RawText!, 1.49m, manual: "COCA COLA LIGHT")));

        // An entry computed for a text the owner had already edited matches only that exact text.
        var edited = Line("COCA COLA ZERO 1,49 A", 1.49m, manual: "COKE ZERO");
        var editedEntry = legacy with { TextHash = ReceiptLineText.Hash(edited) };
        Assert.True(ReceiptLineText.Matches(editedEntry, edited));
        Assert.False(ReceiptLineText.Matches(editedEntry, printed));
    }

    [Fact]
    public void The_occurrence_key_is_shared_by_equivalent_printed_articles_and_absent_for_generic_text()
    {
        var first = ReceiptLineText.OccurrenceKey(Line("BARRETTA PROTEIN 33_LOW 10,0% 1,49", 1.49m));
        var second = ReceiptLineText.OccurrenceKey(Line("BARRETTA PROTEIN 33_LOW 10,0% 1,59", 1.59m));
        Assert.NotNull(first);
        Assert.Equal(first, second);
        Assert.NotEqual(first, ReceiptLineText.OccurrenceKey(Line("BARRETTA PROTEIN 33_LOW 10,0% 1,49", 1.49m, code: "123")));
        Assert.Null(ReceiptLineText.OccurrenceKey(Line("400 G 1,29", 1.29m)));
        Assert.Null(ReceiptLineText.OccurrenceKey(new ReceiptLineVersion { ManualDescription = "Aggiunta a mano" }));
    }

    [Fact]
    public void Alias_texts_try_the_cleaned_text_first_and_the_legacy_text_when_it_differs()
    {
        var line = Line("COCA COLA ZERO 10,0% 1,49", 1.49m);
        var texts = ReceiptLineText.AliasTexts(line);
        Assert.Equal("COCA COLA ZERO", texts[0]);
        Assert.Contains("COCA COLA ZERO 10,0%", texts);
    }

    [Fact]
    public void Anomalies_written_before_X3_deserialize_with_the_new_fields_empty()
    {
        const string json = """
            {"code":"UnreadAmount","eventKind":"Item","rawText":"ORZO 1","amountText":null,"pageIndex":0,"segmentIndex":0,"fragmentIds":["i0f0"],"reason":"MissingToken"}
            """;
        var anomaly = JsonSerializer.Deserialize<ReceiptAnomaly>(json, JsonSerializerOptions.Web)!;
        Assert.Equal(("UnreadAmount", null, null, null), (anomaly.Code, anomaly.LineIdentityId, anomaly.SourceFragmentIds, anomaly.Status));
        var review = JsonSerializer.Deserialize<ReceiptReviewDetails>("""{"warnings":["LineAmountMissing"],"segments":[],"evidence":[]}""", JsonSerializerOptions.Web)!;
        Assert.Null(review.ActiveWarnings);
    }

    [Fact]
    public void An_unedited_line_stays_valid_when_its_stored_identity_hash_came_from_another_cleaning_version()
    {
        // Live DPiù: the stored hash was computed before the truncated amount "0," was recognised as part of the economic tail.
        var line = Line("COCA COLA ZERO LATTINA 22,0% 0,");
        var entry = Entry(line) with { IdentityHash = "0123456789abcdef" };
        Assert.True(ReceiptLineText.Matches(entry, line));
        // An amount correction keeps the display text: still valid.
        Assert.True(ReceiptLineText.Matches(entry, Line(line.RawText!, manual: line.RawText, manualAmount: 0.99m)));
    }

    [Fact]
    public void Adopting_the_commercial_name_drafted_for_the_line_keeps_its_suggestions()
    {
        var line = Line(".CAFFE' GRANI CREMA TRADI 22,0% 11,99", 11.99m);
        var entry = Entry(line) with { Proposal = new ReceiptProductProposal("Caffè Grani Crema Tradizionale", null, null, "AiProposal", null) };
        Assert.True(ReceiptLineText.Matches(entry, Line(line.RawText!, 11.99m, manual: "Caffè Grani Crema Tradizionale")));
        Assert.False(ReceiptLineText.Matches(entry, Line(line.RawText!, 11.99m, manual: "Caffè Grani Intenso")));
    }

    private static ReceiptLineResolution Entry(ReceiptLineVersion line)
        => new(line.LineIdentityId, ReceiptLineText.Hash(line), "Unresolved", "None", null, null, null, true, [], [], null, null, null,
            IdentityHash: ReceiptLineText.IdentityHash(line));
}

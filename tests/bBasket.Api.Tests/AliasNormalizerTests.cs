using bBasket.Domain.Catalog;
using Xunit;

namespace bBasket.Api.Tests;

public sealed class AliasNormalizerTests
{
    [Theory]
    [InlineData("  POMODORI   PELATI 400G ", "pomodori pelati 400g")]
    [InlineData("ＣＩＲＩＯ　ＰＥＬＡＴＩ", "cirio pelati")]
    [InlineData("LATTE UHT 1,5L", "latte uht 1,5l")]
    [InlineData("LATTE UHT 1.5 L", "latte uht 1.5 l")]
    [InlineData("PASTA 6X125G", "pasta 6x125g")]
    [InlineData("PASTA 6×125G", "pasta 6x125g")]
    [InlineData("YOGURT 0,1% GRASSI", "yogurt 0,1% grassi")]
    [InlineData("S.PELLEGRINO-ACQUA/NAT.", "s pellegrino acqua nat")]
    [InlineData("PANE, 500G", "pane 500g")]
    [InlineData("OLIO 2,", "olio 2")]
    [InlineData("CAFFÈ MISCELA", "caffè miscela")]
    // No abbreviation expansion, no dictionary: the printed shorthand stays as printed.
    [InlineData("POM.PEL.", "pom pel")]
    [InlineData("MOZZ. BUFALA", "mozz bufala")]
    public void Normalization_is_conservative_and_keeps_digits_decimals_percent_and_unit_signals(string raw, string expected)
        => Assert.Equal(expected, AliasNormalizer.Normalize(raw));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Empty_text_normalizes_to_nothing(string? raw) => Assert.Equal("", AliasNormalizer.Normalize(raw));

    [Fact]
    public void Normalization_is_idempotent_and_versioned()
    {
        const string raw = "  Tonno  Rio Mare 3x80G (OFFERTA!) ";
        var once = AliasNormalizer.Normalize(raw);
        Assert.Equal(once, AliasNormalizer.Normalize(once));
        Assert.Equal("alias-norm-v1", AliasNormalizer.Version);
    }

    [Theory]
    [InlineData("pom", true)]
    [InlineData("400g", true)]
    [InlineData("6x125g", true)]
    [InlineData("ab 400g", true)]
    [InlineData("12", true)]
    [InlineData("pane", false)]
    [InlineData("pane 400g", false)]
    [InlineData("pomodori pelati 400g", false)]
    public void Short_or_numeric_text_is_generic_and_never_a_discriminating_alias(string normalized, bool generic)
        => Assert.Equal(generic, AliasNormalizer.IsGeneric(normalized));
}

public sealed class PrintedFormatParserTests
{
    [Theory]
    [InlineData("pelati 400g", PrintedDimension.Mass, 400, null)]
    [InlineData("pelati 400 g", PrintedDimension.Mass, 400, null)]
    [InlineData("latte 1,5l", PrintedDimension.Volume, 1500, null)]
    [InlineData("latte 1.5 lt", PrintedDimension.Volume, 1500, null)]
    [InlineData("farina 2kg", PrintedDimension.Mass, 2000, null)]
    [InlineData("vino 75cl", PrintedDimension.Volume, 750, null)]
    [InlineData("tonno 3x80g", PrintedDimension.Mass, 240, 3)]
    [InlineData("birra 12x33cl", PrintedDimension.Volume, 3960, 12)]
    public void Explicit_quantity_and_unit_is_extracted_in_base_units(string text, PrintedDimension dimension, int total, int? count)
    {
        var signal = Assert.Single(PrintedFormatParser.Parse(text));
        Assert.Equal(dimension, signal.Dimension);
        Assert.Equal(total, signal.Total);
        Assert.Equal(count, signal.Count);
    }

    [Theory]
    [InlineData("pasta 500")]
    [InlineData("uova 6")]
    [InlineData("pelati 400 gusti")]
    [InlineData("pesto 1.000g")]
    [InlineData("pane integrale")]
    [InlineData("codice 12345")]
    public void A_bare_number_or_an_ambiguous_separator_is_never_a_weight(string text)
        => Assert.Empty(PrintedFormatParser.Parse(text));

    [Fact]
    public void The_remainder_drops_only_the_format_tokens()
    {
        var (signals, remainder) = PrintedFormatParser.Extract("cirio pelati 380g bio");
        Assert.Single(signals);
        Assert.Equal("cirio pelati bio", remainder);
    }

    [Fact]
    public void Printed_evidence_confirms_contradicts_or_cannot_compare_with_a_pack()
    {
        var pack = new PackShape(400m, "g", null, null, null, null);
        Assert.Equal(PrintedFormatMatch.Matches, PrintedFormatParser.Compare(PrintedFormatParser.Parse("pelati 400g"), pack));
        Assert.Equal(PrintedFormatMatch.Conflicts, PrintedFormatParser.Compare(PrintedFormatParser.Parse("pelati 380g"), pack));
        Assert.Equal(PrintedFormatMatch.Conflicts, PrintedFormatParser.Compare(PrintedFormatParser.Parse("pelati 1l"), pack));
        Assert.Equal(PrintedFormatMatch.NotComparable, PrintedFormatParser.Compare(PrintedFormatParser.Parse("pelati"), pack));
        Assert.Equal(PrintedFormatMatch.NotComparable, PrintedFormatParser.Compare(PrintedFormatParser.Parse("pelati 400g"),
            new PackShape(null, null, null, null, null, null)));
        // 0,4 kg is the same pack as 400 g; a drained weight on the pack is also a valid printed quantity.
        Assert.Equal(PrintedFormatMatch.Matches, PrintedFormatParser.Compare(PrintedFormatParser.Parse("pelati 0,4kg"), pack));
        Assert.Equal(PrintedFormatMatch.Matches, PrintedFormatParser.Compare(PrintedFormatParser.Parse("pelati 240g"),
            new PackShape(400m, "g", 240m, "g", null, null)));
        var multipack = new PackShape(240m, "g", null, null, 3, 80m);
        Assert.Equal(PrintedFormatMatch.Matches, PrintedFormatParser.Compare(PrintedFormatParser.Parse("tonno 3x80g"), multipack));
        Assert.Equal(PrintedFormatMatch.Matches, PrintedFormatParser.Compare(PrintedFormatParser.Parse("tonno 240g"), multipack));
        Assert.Equal(PrintedFormatMatch.Conflicts, PrintedFormatParser.Compare(PrintedFormatParser.Parse("tonno 4x80g"), multipack));
    }
}

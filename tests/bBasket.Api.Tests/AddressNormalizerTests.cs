using bBasket.Domain.Catalog;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>X4: the shared address key (address-norm-v1). Synthetic addresses only.</summary>
public sealed class AddressNormalizerTests
{
    [Theory]
    [InlineData("  Via   Fixture,  1 ", "VIA FIXTURE 1")]
    [InlineData("via fixture, 1", "VIA FIXTURE 1")]
    [InlineData("Via Perù 3", "VIA PERU 3")]
    [InlineData("V. Fixture 1", "VIA FIXTURE 1")]
    [InlineData("V.Fixture 1", "VIA FIXTURE 1")]
    [InlineData("V.le Fixture 10", "VIALE FIXTURE 10")]
    [InlineData("V.LE FIXTURE 10", "VIALE FIXTURE 10")]
    [InlineData("P.zza Fixture 2", "PIAZZA FIXTURE 2")]
    [InlineData("P.za Fixture 2", "PIAZZA FIXTURE 2")]
    [InlineData("C.so Fixture 7", "CORSO FIXTURE 7")]
    [InlineData("L.go Fixture 5", "LARGO FIXTURE 5")]
    [InlineData("Str. Fixture 9", "STRADA FIXTURE 9")]
    [InlineData("Loc. Fixture 4", "LOCALITA FIXTURE 4")]
    [InlineData("Fraz. Fixture 4", "FRAZIONE FIXTURE 4")]
    [InlineData("Via Fixture s.n.c.", "VIA FIXTURE SNC")]
    [InlineData("Via Fixture SNC", "VIA FIXTURE SNC")]
    [InlineData("Via Fixture n. 12", "VIA FIXTURE 12")]
    [InlineData("Via Fixture N° 12", "VIA FIXTURE 12")]
    [InlineData("Via Fixture 12/A", "VIA FIXTURE 12A")]
    [InlineData("Via Fixture 12A", "VIA FIXTURE 12A")]
    [InlineData("Via Fixture 12 A", "VIA FIXTURE 12A")]
    [InlineData("Via Fixture １２", "VIA FIXTURE 12")]
    // R1-2: the key is street + civic only; postal code, city and province never change it.
    [InlineData("Via Fixture 12 - 00100 Roma", "VIA FIXTURE 12")]
    [InlineData("Via Fixture 12, 00100 Roma RM", "VIA FIXTURE 12")]
    [InlineData("Via Fixture 12 00100 Roma (RM)", "VIA FIXTURE 12")]
    [InlineData("Via Fixture 12 (MI)", "VIA FIXTURE 12")]
    public void Variants_of_one_address_share_one_key(string raw, string expected)
        => Assert.Equal(expected, AddressNormalizer.Normalize(raw));

    [Fact]
    public void A_street_ending_with_a_province_like_word_keeps_it_without_a_civic_number()
    {
        Assert.Equal("VIA DEL RE", AddressNormalizer.Normalize("Via del Re"));
        Assert.Equal("VIA DEL RE 3", AddressNormalizer.Normalize("Via del Re 3"));
        Assert.Equal("12345", AddressNormalizer.Normalize("12345"));
    }

    [Fact]
    public void A_printed_line_splits_at_its_postal_code()
    {
        Assert.Equal(("Via Fixture 12", "00100", "Roma"), AddressNormalizer.Split("Via Fixture 12, 00100 Roma RM"));
        Assert.Equal(("Via Fixture 12", "00100", "Roma"), AddressNormalizer.Split("Via Fixture 12 - 00100 Roma (RM)"));
        Assert.Equal(("Via Fixture 12", (string?)null, (string?)null), AddressNormalizer.Split("Via Fixture 12"));
        Assert.Equal(AddressNormalizer.Normalize("Via Fixture 12"), AddressNormalizer.Normalize(AddressNormalizer.Split("Via Fixture 12, 00100 Roma").Street));
    }

    [Fact]
    public void A_different_civic_number_is_a_different_key()
    {
        Assert.NotEqual(AddressNormalizer.Normalize("Via Fixture 1"), AddressNormalizer.Normalize("Via Fixture 11"));
        Assert.NotEqual(AddressNormalizer.Normalize("Via Fixture 12"), AddressNormalizer.Normalize("Via Fixture 12/A"));
        Assert.NotEqual(AddressNormalizer.Normalize("Via Fixture 1"), AddressNormalizer.Normalize("Via Fixture"));
        Assert.Equal(AddressNormalizer.Normalize("V. Fixture 1"), AddressNormalizer.Normalize("via fixture 1"));
    }

    [Theory]
    // Ambiguous or unknown shorthand stays as printed (S. is San, Santa or Strada; a bare P. is not a street type).
    [InlineData("S. Fixture 3", "S FIXTURE 3")]
    [InlineData("P. Fixture 3", "P FIXTURE 3")]
    [InlineData("V.Leonardo Fixture 3", "VIA LEONARDO FIXTURE 3")]
    [InlineData("Vicolo Fixture 3", "VICOLO FIXTURE 3")]
    [InlineData("Via Vittorio V Fixture 3", "VIA VITTORIO V FIXTURE 3")]
    [InlineData("Zona Ind. Fixture 3", "ZONA IND FIXTURE 3")]
    public void Ambiguous_abbreviations_are_left_untouched(string raw, string expected)
        => Assert.Equal(expected, AddressNormalizer.Normalize(raw));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" ., - ")]
    [InlineData(null)]
    public void Text_without_letters_or_digits_has_no_key(string? raw) => Assert.Null(AddressNormalizer.Normalize(raw));

    [Fact]
    public void Civic_and_postal_code_are_read_only_when_unambiguous()
    {
        Assert.Equal("12", AddressNormalizer.Civic(AddressNormalizer.Normalize("Via Fixture 12 00100 Roma")));
        Assert.Equal("12A", AddressNormalizer.Civic(AddressNormalizer.Normalize("Via Fixture 12/A")));
        Assert.Equal("SNC", AddressNormalizer.Civic(AddressNormalizer.Normalize("Via Fixture s.n.c.")));
        Assert.Null(AddressNormalizer.Civic(AddressNormalizer.Normalize("Via Fixture")));
        Assert.Equal("00100", AddressNormalizer.PostalCode("Via Fixture 12, 00100 Roma"));
        Assert.Null(AddressNormalizer.PostalCode("Via Fixture 12"));
        Assert.Null(AddressNormalizer.PostalCode("00100 Via Fixture 12, 00200 Roma"));
    }

    [Fact]
    public void The_version_is_stable() => Assert.Equal("address-norm-v1", AddressNormalizer.Version);
}

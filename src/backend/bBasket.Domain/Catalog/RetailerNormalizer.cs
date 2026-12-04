using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace bBasket.Domain.Catalog;

/// <summary>
/// The one definition of the small retailer facts compared as text, shared by the API writes, the approval anti-duplicate rules
/// and the deterministic store resolver. Equality only, no fuzzy logic. Store addresses use <see cref="AddressNormalizer"/>.
/// </summary>
public static partial class RetailerNormalizer
{
    /// <summary>
    /// Catalog name key (chain names and aliases, legal names, brand and product names): canonical decomposition, diacritics
    /// removed, upper case, every non letter/digit folded to a single space. Null when nothing is left.
    /// The persisted keys of the released catalog use this exact form: changing it needs a data migration.
    /// </summary>
    public static string? NameKey(string? value)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        var builder = new StringBuilder(value.Length);
        foreach (var character in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
            builder.Append(char.IsLetterOrDigit(character) ? char.ToUpperInvariant(character) : ' ');
        }
        var key = Spaces().Replace(builder.ToString(), " ").Trim();
        return key.Length == 0 ? null : key;
    }

    /// <summary>
    /// A VAT number: separators (space, dot, dash, slash) dropped, upper case, and the country prefix removed only when it equals the
    /// given non-empty country. Without a country nothing is removed (a bare <c>01234567890</c> keeps all its digits). Null when not
    /// plausible (2..20 ASCII letters or digits).
    /// </summary>
    public static string? Vat(string? value, string? country)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var vat = new string(value.Trim().ToUpperInvariant().Where(character => character is not (' ' or '.' or '-' or '/')).ToArray());
        if (country is { Length: > 0 } prefix && vat.Length > prefix.Length && vat.StartsWith(prefix, StringComparison.Ordinal))
            vat = vat[prefix.Length..];
        return vat.Length is >= 2 and <= 20 && vat.All(char.IsAsciiLetterOrDigit) ? vat : null;
    }

    /// <summary>The two-letter country prefix of a printed VAT number (<c>IT0123...</c> is IT), or null.</summary>
    public static string? VatCountry(string? value)
    {
        var text = value?.Trim().ToUpperInvariant();
        return text is { Length: > 2 } && char.IsAsciiLetterUpper(text[0]) && char.IsAsciiLetterUpper(text[1]) ? text[..2] : null;
    }

    /// <summary>A postal code without spaces, upper case; null when empty.</summary>
    public static string? PostalCode(string? value)
    {
        value = value?.Replace(" ", "", StringComparison.Ordinal).Trim().ToUpperInvariant();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>A store code as compared within its chain: trimmed, upper case; null when empty.</summary>
    public static string? StoreCode(string? value)
    {
        value = value?.Trim().ToUpperInvariant();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    [GeneratedRegex(" {2,}")]
    private static partial Regex Spaces();
}

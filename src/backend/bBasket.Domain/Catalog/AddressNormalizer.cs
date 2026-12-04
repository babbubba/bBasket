using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace bBasket.Domain.Catalog;

/// <summary>
/// Versioned, deliberately conservative normalizer for printed store addresses (<c>address-norm-v1</c>), shared by every
/// write and every lookup of a store address. The key is the street and civic number only, whatever the printed layout:
/// <list type="bullet">
/// <item>Unicode NFKC, then diacritics removed and upper case; punctuation folded to single spaces.</item>
/// <item>The unambiguous Italian street-type abbreviations at the start of the address are expanded (<c>V.</c> VIA, <c>V.LE</c> VIALE,
/// <c>P.ZZA</c>/<c>P.ZA</c> PIAZZA, <c>C.SO</c> CORSO, <c>L.GO</c> LARGO, <c>STR.</c> STRADA, <c>LOC.</c> LOCALITA, <c>FRAZ.</c> FRAZIONE).</item>
/// <item><c>S.N.C.</c>/<c>SNC</c> become <c>SNC</c> (no civic number); the civic marker <c>N.</c>/<c>N°</c> before a number is dropped;
/// a civic letter joins its number: <c>12 A</c> = <c>12/A</c> = <c>12A</c>.</item>
/// <item>Everything from the first isolated five-digit postal code on (postal code, city, province) is cut, so
/// <c>Via X 12, 00100 Roma RM</c> and <c>Via X 12</c> are the same key; a province code ending the line after the civic number (<c>MI</c>, <c>(MI)</c>) is dropped.</item>
/// </list>
/// Anything ambiguous (<c>S.</c> SAN or STRADA, a bare <c>P.</c>, ...) is left untouched, and a different civic number is a
/// different key. There is no fuzzy logic here: equality only. Any change of behavior needs a new version string.
/// </summary>
public static partial class AddressNormalizer
{
    public const string Version = "address-norm-v1";

    /// <summary>Normalized street + civic key, or null when the text has no letters or digits before the postal code.</summary>
    public static string? Normalize(string? raw)
    {
        var tokens = Tokens(raw, out _);
        return tokens is null || tokens.Count == 0 ? null : string.Join(' ', tokens);
    }

    /// <summary>
    /// The locality part of a printed address that <see cref="Normalize"/> leaves out of the street key: the postal code when exactly
    /// one is printed, otherwise the province code ending the line after a civic number (<c>Via X 12 MI</c> is <c>MI</c>), otherwise
    /// null (city words printed without a postal code stay in the street key). Grouping only; never a lookup of a store.
    /// </summary>
    public static string? Locality(string? raw)
    {
        if (PostalCode(raw) is { } postal) return postal;
        return Tokens(raw, out var province) is null ? null : province;
    }

    /// <summary>
    /// Every word of a text folded exactly like an address key (NFKC, no diacritics, upper case, street type expanded, punctuation
    /// folded, civic marker dropped, civic letter joined), without cutting the postal code, city or province. Search only (the store
    /// search column and its query words); never a lookup key. Empty when the text has no letters or digits.
    /// </summary>
    public static string[] SearchWords(string? raw) => Words(raw)?.ToArray() ?? [];

    private static List<string>? Words(string? raw)
    {
        var text = Fold(raw);
        if (text is null) return null;
        // The street type is expanded on the dotted raw form ("V.ROMA", "P.ZZA GARIBALDI"), before punctuation is folded.
        var start = StreetType().Match(text);
        if (start.Success)
        {
            var abbreviation = Types.First(entry => start.Groups[entry.Key].Success);
            text = abbreviation.Value + " " + text[start.Length..];
        }

        var folded = new StringBuilder(text.Length);
        foreach (var character in text) folded.Append(char.IsLetterOrDigit(character) ? character : ' ');
        var key = Spaces().Replace(folded.ToString(), " ").Trim();
        key = NoCivicNumber().Replace(key, "SNC");
        key = CivicMarker().Replace(key, "");
        key = CivicLetter().Replace(key, "$1$2");
        return key.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    private static List<string>? Tokens(string? raw, out string? province)
    {
        province = null;
        var tokens = Words(raw);
        if (tokens is null) return null;
        // The postal code starts the locality part of the line (city, province): the key is what comes before it.
        var postal = tokens.Count < 2 ? -1 : tokens.FindIndex(1, token => token.Length == 5 && token.All(char.IsAsciiDigit));
        if (postal > 0) tokens.RemoveRange(postal, tokens.Count - postal);
        // A trailing province code follows the civic number ("Via X 12 Roma RM"); a street that ends with such a word ("Via del Re")
        // has no civic number before it and is kept.
        if (tokens.Count >= 3 && Provinces.Contains(tokens[^1]) &&
            tokens.Take(tokens.Count - 1).Any(token => token == "SNC" || CivicToken().IsMatch(token)))
        {
            province = tokens[^1];
            tokens.RemoveAt(tokens.Count - 1);
        }
        return tokens;
    }

    /// <summary>
    /// Best-effort civic number of a normalized address: the last short number (optionally with a letter) or <c>SNC</c>.
    /// Used only to qualify candidates, never to match.
    /// </summary>
    public static string? Civic(string? normalized)
    {
        if (normalized is null) return null;
        string? civic = null;
        foreach (var token in normalized.Split(' '))
            if (token == "SNC" || CivicToken().IsMatch(token)) civic = token;
        return civic;
    }

    /// <summary>The five-digit postal code printed in an address (or null when absent or ambiguous).</summary>
    public static string? PostalCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var codes = PostalToken().Matches(raw).Select(match => match.Value).Distinct(StringComparer.Ordinal).ToArray();
        return codes.Length == 1 ? codes[0] : null;
    }

    /// <summary>
    /// Splits a printed address line at its unambiguous postal code: the street part (as printed, trimmed of separators), the postal
    /// code and the words after it without a final province code ("Via X 12, 00100 Roma RM" is "Via X 12", "00100", "Roma").
    /// Without one unambiguous postal code the whole text is the street and the other parts are null.
    /// </summary>
    public static (string? Street, string? PostalCode, string? City) Split(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (null, null, null);
        var text = raw.Trim();
        var postal = PostalCode(text);
        if (postal is null) return (text, null, null);
        var index = PostalToken().Match(text).Index;
        var street = text[..index].Trim(' ', ',', '-', '.', ';');
        var tail = text[(index + postal.Length)..].Trim(' ', ',', '-', '.', ';');
        tail = ProvinceSuffix().Replace(tail, "").Trim(' ', ',', '-', '.', '(', ')');
        return (street.Length == 0 ? null : street, postal, tail.Length is > 0 and <= 120 && tail.Any(char.IsLetter) ? tail : null);
    }

    /// <summary>NFKC, ordinal indicators dropped, diacritics removed, upper case; null when empty.</summary>
    private static string? Fold(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        // Ordinal indicators (N°, Nº) are not letters of the address: NFKC would turn them into O and A.
        var compatible = raw.Replace('º', ' ').Replace('ª', ' ').Replace('°', ' ').Normalize(NormalizationForm.FormKC);
        var builder = new StringBuilder(compatible.Length);
        foreach (var character in compatible.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
            builder.Append(char.ToUpperInvariant(character));
        }
        var text = builder.ToString().Normalize(NormalizationForm.FormC).Trim();
        return text.Length == 0 ? null : text;
    }

    private static readonly KeyValuePair<string, string>[] Types =
    [
        new("viale", "VIALE"), new("piazza", "PIAZZA"), new("corso", "CORSO"), new("largo", "LARGO"),
        new("strada", "STRADA"), new("localita", "LOCALITA"), new("frazione", "FRAZIONE"), new("via", "VIA")
    ];

    /// <summary>Italian province codes, dropped only as the last token after a civic number.</summary>
    private static readonly HashSet<string> Provinces = new(StringComparer.Ordinal)
    {
        "AG", "AL", "AN", "AO", "AP", "AQ", "AR", "AT", "AV", "BA", "BG", "BI", "BL", "BN", "BO", "BR", "BS", "BT", "BZ", "CA", "CB", "CE",
        "CH", "CL", "CN", "CO", "CR", "CS", "CT", "CZ", "EN", "FC", "FE", "FG", "FI", "FM", "FR", "GE", "GO", "GR", "IM", "IS", "KR", "LC",
        "LE", "LI", "LO", "LT", "LU", "MB", "MC", "ME", "MI", "MN", "MO", "MS", "MT", "NA", "NO", "NU", "OR", "PA", "PC", "PD", "PE", "PG",
        "PI", "PN", "PO", "PR", "PT", "PU", "PV", "PZ", "RA", "RC", "RE", "RG", "RI", "RM", "RN", "RO", "SA", "SI", "SO", "SP", "SR", "SS",
        "SU", "SV", "TA", "TE", "TN", "TO", "TP", "TR", "TS", "TV", "UD", "VA", "VB", "VC", "VE", "VI", "VR", "VT", "VV"
    };

    [GeneratedRegex(@"^(?:(?<viale>V\.LE\.?(?![A-Z])|VLE\.)|(?<piazza>P\.ZZA\.?(?![A-Z])|P\.ZA\.?(?![A-Z])|PZZA\.|PZA\.)|(?<corso>C\.SO\.?(?![A-Z])|CSO\.)|(?<largo>L\.GO\.?(?![A-Z])|LGO\.)|(?<strada>STR\.)|(?<localita>LOC\.)|(?<frazione>FRAZ\.)|(?<via>V\.))\s*")]
    private static partial Regex StreetType();

    [GeneratedRegex(" {2,}")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"(?<![A-Z0-9])S N C(?![A-Z0-9])")]
    private static partial Regex NoCivicNumber();

    [GeneratedRegex(@"(?<![A-Z0-9])N (?=\d)")]
    private static partial Regex CivicMarker();

    /// <summary>A one-letter civic suffix joins its number once punctuation is folded: "12/A", "12 A" and "12A" are "12A".</summary>
    [GeneratedRegex(@"(?<![A-Z0-9])(\d{1,4}) ([A-Z])(?![A-Z0-9])")]
    private static partial Regex CivicLetter();

    [GeneratedRegex(@"^\d{1,4}[A-Z]?$")]
    private static partial Regex CivicToken();

    [GeneratedRegex(@"(?<!\d)\d{5}(?!\d)")]
    private static partial Regex PostalToken();

    [GeneratedRegex(@"[\s,(]+[A-Za-z]{2}\)?$")]
    private static partial Regex ProvinceSuffix();
}

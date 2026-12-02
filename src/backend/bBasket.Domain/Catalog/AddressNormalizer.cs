using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace bBasket.Domain.Catalog;

/// <summary>
/// Versioned, deliberately conservative normalizer for printed store addresses (<c>address-norm-v1</c>), shared by every
/// write and every lookup of a store address: accents removed, upper case, punctuation folded to single spaces, the
/// unambiguous Italian street-type abbreviations at the start of the address expanded (<c>V.</c> VIA, <c>V.LE</c> VIALE,
/// <c>P.ZZA</c>/<c>P.ZA</c> PIAZZA, <c>C.SO</c> CORSO, <c>L.GO</c> LARGO, <c>STR.</c> STRADA, <c>LOC.</c> LOCALITA,
/// <c>FRAZ.</c> FRAZIONE), <c>S.N.C.</c>/<c>SNC</c> unified as <c>SNC</c> (no civic number), a civic letter glued to its
/// number (<c>12/A</c> becomes <c>12A</c>) and the civic marker <c>N.</c>/<c>N°</c> dropped before a number.
/// Anything ambiguous (<c>S.</c> SAN or STRADA, a bare <c>P.</c>, ...) is left untouched, and a different civic number is a
/// different key. There is no fuzzy logic here: equality only. Any change of behavior needs a new version string.
/// </summary>
public static partial class AddressNormalizer
{
    public const string Version = "address-norm-v1";

    /// <summary>Normalized key, or null when the text has no letters or digits.</summary>
    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var builder = new StringBuilder(raw.Length);
        foreach (var character in raw.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
            builder.Append(char.ToUpperInvariant(character));
        }
        // Ordinal indicators (N°, Nº) are not letters of the address; a civic letter after a slash joins its number (12/A = 12A).
        var text = CivicLetter().Replace(builder.ToString().Replace('º', ' ').Replace('ª', ' ').Trim(), "$1$2");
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
        return key.Length == 0 ? null : key;
    }

    /// <summary>
    /// Best-effort civic number of a normalized address: the last short number (optionally with a letter) or <c>SNC</c> that is
    /// not a five-digit postal code. Used only to qualify candidates, never to match.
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

    private static readonly KeyValuePair<string, string>[] Types =
    [
        new("viale", "VIALE"), new("piazza", "PIAZZA"), new("corso", "CORSO"), new("largo", "LARGO"),
        new("strada", "STRADA"), new("localita", "LOCALITA"), new("frazione", "FRAZIONE"), new("via", "VIA")
    ];

    [GeneratedRegex(@"^(?:(?<viale>V\.LE\.?(?![A-Z])|VLE\.)|(?<piazza>P\.ZZA\.?(?![A-Z])|P\.ZA\.?(?![A-Z])|PZZA\.|PZA\.)|(?<corso>C\.SO\.?(?![A-Z])|CSO\.)|(?<largo>L\.GO\.?(?![A-Z])|LGO\.)|(?<strada>STR\.)|(?<localita>LOC\.)|(?<frazione>FRAZ\.)|(?<via>V\.))\s*")]
    private static partial Regex StreetType();

    [GeneratedRegex(" {2,}")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"(?<![A-Z0-9])S N C(?![A-Z0-9])")]
    private static partial Regex NoCivicNumber();

    [GeneratedRegex(@"(?<![A-Z0-9])N (?=\d)")]
    private static partial Regex CivicMarker();

    [GeneratedRegex(@"(?<![A-Z0-9])(\d{1,4}) ?/ ?([A-Z])(?![A-Z0-9])")]
    private static partial Regex CivicLetter();

    [GeneratedRegex(@"^\d{1,4}[A-Z]?$")]
    private static partial Regex CivicToken();

    [GeneratedRegex(@"(?<!\d)\d{5}(?!\d)")]
    private static partial Regex PostalToken();
}

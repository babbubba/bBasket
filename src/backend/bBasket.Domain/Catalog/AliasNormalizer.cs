using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace bBasket.Domain.Catalog;

/// <summary>
/// Versioned, deliberately conservative normalizer for printed receipt text (<c>alias-norm-v1</c>): Unicode NFKC,
/// invariant lower case, punctuation folded to single spaces. Digits, a decimal separator between two digits, percent
/// signs and every unit or format signal (<c>400g</c>, <c>1,5l</c>, <c>6x125g</c>) are kept. There is no abbreviation
/// expansion, no accent stripping and no dictionary; the raw text is never modified by the caller. Any change of
/// behavior requires a new version string so stored aliases stay interpretable.
/// </summary>
public static partial class AliasNormalizer
{
    public const string Version = "alias-norm-v1";

    /// <summary>Normalized length under which a text is too short to discriminate a product.</summary>
    public const int MinimumLetters = 4;

    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var text = DigitMultiplication().Replace(raw.Normalize(NormalizationForm.FormKC), "x").ToLowerInvariant();
        var builder = new StringBuilder(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (char.IsLetterOrDigit(character) || character == '%')
            {
                builder.Append(character);
            }
            else if (character is '.' or ',' && index > 0 && index + 1 < text.Length &&
                     char.IsAsciiDigit(text[index - 1]) && char.IsAsciiDigit(text[index + 1]))
            {
                builder.Append(character);
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
            {
                builder.Append(character);
            }
            else
            {
                builder.Append(' ');
            }
        }

        return Spaces().Replace(builder.ToString(), " ").Trim();
    }

    /// <summary>
    /// A text that cannot identify a product on its own: shorter than four normalized characters, or fewer than four
    /// letters once digits, units and format signals are removed (<c>400g</c>, <c>6x125g</c>, <c>ab 400g</c>).
    /// Generic text is never auto-matched; it may only produce candidates.
    /// </summary>
    public static bool IsGeneric(string normalized)
    {
        if (normalized.Length < MinimumLetters) return true;
        var remainder = PrintedFormatParser.Extract(normalized).Remainder;
        return remainder.Count(char.IsLetter) < MinimumLetters;
    }

    [GeneratedRegex(@"(?<=\d)\s*×\s*(?=\d)")]
    private static partial Regex DigitMultiplication();

    [GeneratedRegex(" {2,}")]
    private static partial Regex Spaces();
}

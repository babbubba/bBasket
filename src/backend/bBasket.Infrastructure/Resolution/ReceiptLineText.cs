using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;

namespace bBasket.Infrastructure.Resolution;

/// <summary>
/// Text of a draft line as the resolution step and the review editor see it (<c>line-text-v2</c>, X3).
/// <c>RawText</c> is immutable. <see cref="PrintedDescription"/> is the printed description without its economic tail (amounts of
/// the line, money in the tail even when unreadable, VAT rates and letters, currency and markers); <see cref="IdentityText"/> is what
/// identifies the product (the owner's edit, cleaned the same way, else the printed description). <see cref="IdentityHash"/>
/// fingerprints the identity only: it does not depend on prices, VAT, quantity, case or punctuation, so correcting an amount never
/// invalidates the resolution, while changing the product text (Zero to Light) does. Digits, percentages and units inside the
/// description (<c>33_LOW</c>, <c>100% ARABICA</c>, <c>400 G</c>, <c>6X125 G</c>) are never removed: only a contiguous tail is.
/// <c>alias-norm-v1</c> is unchanged.
/// </summary>
public static partial class ReceiptLineText
{
    public const string Version = "line-text-v2";
    public const string IdentityVersion = "line-id-v1";
    public const string OccurrenceVersion = "line-occ-v1";

    private static readonly decimal[] StandardRates = [4m, 5m, 10m, 22m];

    /// <summary>Description shown to the owner: the manual description, else the printed fragments joined on one line.</summary>
    public static string? Display(ReceiptLineVersion line) => line.ManualDescription ?? PrintedJoined(line);

    /// <summary>The printed fragments joined on one line (the legacy display of a line the owner never edited).</summary>
    public static string? PrintedJoined(ReceiptLineVersion line)
        => line.RawText is { } raw ? string.Join(' ', raw.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) : null;

    /// <summary>Legacy fingerprint of the display text (<c>TextHash</c> of resolution entries written before X3).</summary>
    public static string Hash(ReceiptLineVersion line) => Sha(Display(line) ?? "");

    /// <summary>True when the owner's description differs from the printed text: only then it is an edit.</summary>
    public static bool IsEdited(ReceiptLineVersion line)
        => line.ManualDescription is { Length: > 0 } manual &&
           (PrintedJoined(line) is not { } joined || !string.Equals(manual.Trim(), joined.Trim(), StringComparison.Ordinal));

    /// <summary>
    /// The printed description of the line: the first printed row, or every non-economic row of a multi-row article, each without its
    /// economic tail. Null for a line that has no printed text (added by hand).
    /// </summary>
    public static string? PrintedDescription(ReceiptLineVersion line)
    {
        if (line.RawText is not { } raw) return null;
        var fragments = raw.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (fragments.Length == 0) return null;
        var amounts = LineAmounts(line);
        var parts = new List<string>();
        for (var index = 0; index < fragments.Length; index++)
        {
            var cleaned = StripTail(fragments[index], amounts, line.VatRate);
            // A later row joins the name only when it is plain descriptive text (a wrapped description): quantity and price rows
            // ("2 x 1,49"), code rows ("COD K1") and anything with a digit are the article's data, not its name.
            if (index > 0 && (cleaned.Length == 0 || IsQuantityRow(cleaned) || cleaned.Any(char.IsDigit))) continue;
            if (cleaned.Length > 0) parts.Add(cleaned);
        }
        var text = string.Join(' ', parts);
        return text.Length > 0 ? text : fragments[0];
    }

    /// <summary>The text that identifies the product of the line: an edited description (cleaned of its economic tail), else the printed one.</summary>
    public static string? IdentityText(ReceiptLineVersion line)
    {
        if (IsEdited(line))
        {
            var manual = line.ManualDescription!;
            var cleaned = StripTail(manual, LineAmounts(line), line.VatRate);
            return cleaned.Length > 0 ? cleaned : manual;
        }
        return PrintedDescription(line) ?? line.ManualDescription;
    }

    /// <summary>Fingerprint of the line identity (<c>line-id-v1</c>): 16 hex digits.</summary>
    public static string IdentityHash(ReceiptLineVersion line) => IdentityHashOf(IdentityText(line), line.PrintedCode);

    private static string IdentityHashOf(string? text, string? printedCode)
        => Sha($"{IdentityVersion}|{AliasNormalizer.Normalize(text)}|{printedCode}");

    /// <summary>
    /// Key shared by equivalent occurrences of the same printed article: cleaned printed text (normalized), printed code and kind.
    /// Null when the line has no printed text or the text is too generic to tell products apart.
    /// </summary>
    public static string? OccurrenceKey(ReceiptLineVersion line)
    {
        var printed = AliasNormalizer.Normalize(PrintedDescription(line));
        if (printed.Length == 0 || AliasNormalizer.IsGeneric(printed)) return null;
        return Sha($"{OccurrenceVersion}|{printed}|{line.PrintedCode}|{line.Kind}");
    }

    /// <summary>
    /// Whether a stored resolution entry still describes the line. New entries compare the identity hash. Legacy entries (no
    /// identity hash) are valid for the exact text they were computed for, or for the printed text when the line's identity is still
    /// the printed one (an amount correction or a cleaned description does not invalidate them).
    /// </summary>
    public static bool Matches(ReceiptLineResolution entry, ReceiptLineVersion line)
    {
        // The exact text the entry was computed for is always valid, whatever the cleaning version (line-text-v2 or later)
        // computed its identity hash from: only an edit of the description can make a suggestion stale.
        if (string.Equals(entry.TextHash, Hash(line), StringComparison.Ordinal)) return true;
        var current = IdentityHash(line);
        // Adopting the commercial name the resolver drafted for this very line is a rename, not another product.
        if (IsEdited(line) && entry.Proposal?.Name is { Length: > 0 } drafted && IdentityText(line) is { } text &&
            string.Equals(AliasNormalizer.Normalize(text), AliasNormalizer.Normalize(drafted), StringComparison.Ordinal)) return true;
        if (entry.IdentityHash is { } stored) return string.Equals(stored, current, StringComparison.Ordinal);
        var printed = PrintedJoined(line);
        return printed is not null && string.Equals(entry.TextHash, Sha(printed), StringComparison.Ordinal) &&
               string.Equals(IdentityHashOf(PrintedDescription(line), line.PrintedCode), current, StringComparison.Ordinal);
    }

    /// <summary>
    /// The legacy product text of the resolution step (manual text, else the first printed fragment without the line's own amounts and
    /// the rate or VAT letter printed right after them). Kept only to look up aliases written before <c>line-text-v2</c>.
    /// </summary>
    public static string? Resolution(ReceiptLineVersion line)
    {
        if (line.ManualDescription is { Length: > 0 } manual) return manual;
        var first = line.RawText?.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (first is null) return null;
        var tokens = first.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var kept = new List<string>();
        var afterAmount = false;
        foreach (var token in tokens)
        {
            if (IsPrintedAmount(token, line))
            {
                afterAmount = true;
                continue;
            }
            if (afterAmount && (token.Length == 1 && char.IsLetter(token[0]) || token.EndsWith('%'))) continue;
            afterAmount = false;
            kept.Add(token);
        }
        var text = string.Join(' ', kept);
        return text.Length > 0 ? text : first;
    }

    /// <summary>The texts an alias may have been written with for this line, current first: the identity text, then the legacy text when different.</summary>
    public static IReadOnlyList<string> AliasTexts(ReceiptLineVersion line)
    {
        var texts = new List<string>();
        foreach (var text in new[] { IdentityText(line), Resolution(line) })
            if (!string.IsNullOrWhiteSpace(text) && !texts.Contains(text, StringComparer.Ordinal)) texts.Add(text);
        return texts;
    }

    // ---- Economic tail ----------------------------------------------------------------------------------------------

    private static decimal[] LineAmounts(ReceiptLineVersion line)
        => new[] { line.PrintedAmount, line.PrintedUnitPrice, line.ManualLineAmount, line.ManualUnitPrice }
            .Where(value => value.HasValue).Select(value => Math.Abs(value!.Value)).Distinct().ToArray();

    /// <summary>
    /// Removes the contiguous economic tail of a printed row: markers (<c>*</c>, currency), money amounts (two decimals, the line's own
    /// amounts, or unreadable like <c>*,**</c>), a quantity multiplier before them (<c>2 x</c>), VAT rates (<c>10,0%</c>, or 4/5/10/22
    /// next to an amount) and a single VAT letter. Scanning stops at the first token that is none of these.
    /// </summary>
    internal static string StripTail(string text, IReadOnlyCollection<decimal> amounts, decimal? vatRate)
    {
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var economic = false;
        while (tokens.Count > 0)
        {
            var token = tokens[^1];
            var previous = tokens.Count > 1 ? tokens[^2] : null;
            if (IsMarker(token)) { tokens.RemoveAt(tokens.Count - 1); continue; }
            if (IsMoney(token, amounts)) { tokens.RemoveAt(tokens.Count - 1); economic = true; continue; }
            var besideAmount = economic || previous is not null && (IsMoney(previous, amounts) || IsRatePercent(previous));
            if (IsRate(token, vatRate, besideAmount)) { tokens.RemoveAt(tokens.Count - 1); economic = true; continue; }
            if (economic && IsMultiplier(token) && previous is not null && IsNumber(previous))
            {
                tokens.RemoveRange(tokens.Count - 2, 2);
                continue;
            }
            if (token.Length == 1 && char.IsLetter(token[0]) && besideAmount &&
                !(previous is not null && char.IsDigit(previous[^1]) && char.ToUpperInvariant(token[0]) is 'L' or 'G'))
            {
                tokens.RemoveAt(tokens.Count - 1);
                economic = true;
                continue;
            }
            break;
        }
        return string.Join(' ', tokens);
    }

    private static bool IsMarker(string token)
    {
        var core = token.Trim('*', '€');
        return core.Length == 0 || core.Equals("EUR", StringComparison.OrdinalIgnoreCase) || core.Equals("EURO", StringComparison.OrdinalIgnoreCase) ||
               EuroPer().IsMatch(core);
    }

    private static bool IsMoney(string token, IReadOnlyCollection<decimal> amounts)
    {
        if (Unreadable().IsMatch(token.Trim('€', '-', '−', '+'))) return true;
        var core = MoneyCore(token);
        if (core.Length == 0) return false;
        if (TwoDecimals().IsMatch(core)) return true;
        return Decimals().IsMatch(core) && Parse(core) is { } value && amounts.Contains(value);
    }

    private static string MoneyCore(string token) => token.Trim('*', '€').Trim('-', '−', '+');

    private static bool IsRatePercent(string token) => Percent().IsMatch(token);

    private static bool IsRate(string token, decimal? vatRate, bool besideAmount)
    {
        var percent = Percent().Match(token);
        if (percent.Success)
        {
            var value = Parse(percent.Groups[1].Value);
            var hasDecimals = percent.Groups[1].Value.AsSpan().IndexOfAny(',', '.') >= 0;
            // "10,0%" is printed like a VAT rate; "4%" or "10%" alone could be a fat or alcohol percentage: only next to an amount.
            return value is { } rate && (StandardRates.Contains(rate) || vatRate == rate) && (besideAmount || hasDecimals);
        }
        return besideAmount && Number().IsMatch(token) && Parse(token) is { } bare && (StandardRates.Contains(bare) || vatRate == bare);
    }

    private static bool IsNumber(string token) => Number().IsMatch(token);
    private static bool IsMultiplier(string token) => token is "x" or "X" or "×";

    private static bool IsQuantityRow(string cleaned)
        => cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(token =>
            IsNumber(token) || IsMultiplier(token) || IsMarker(token) ||
            token.Trim('.').ToLowerInvariant() is "kg" or "pz" or "pcs" or "nr" or "n");

    private static decimal? Parse(string text)
        => decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? Math.Abs(value) : null;

    private static bool IsPrintedAmount(string token, ReceiptLineVersion line)
    {
        var text = token.Trim('-', '−', '€');
        if (text.Length == 0 || !text.Any(character => character is ',' or '.')) return false;
        if (!decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) return false;
        return line.PrintedAmount is { } amount && value == Math.Abs(amount) ||
               line.PrintedUnitPrice is { } price && value == Math.Abs(price);
    }

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))).Substring(0, 16);

    [GeneratedRegex(@"^\d+[.,]\d{2}$")]
    private static partial Regex TwoDecimals();

    [GeneratedRegex(@"^\d+[.,]\d+$")]
    private static partial Regex Decimals();

    // Unreadable or truncated amounts: masked digits (*,** / 0,*) or a cut decimal part (0, / ,99). A complete number such as 1,5 is not.
    [GeneratedRegex(@"^(?=.*[*?#]|.*[.,]$|[.,])[\d*?#]*[.,][\d*?#]*$")]
    private static partial Regex Unreadable();

    [GeneratedRegex(@"^(\d+(?:[.,]\d+)?)%$")]
    private static partial Regex Percent();

    [GeneratedRegex(@"^\d+(?:[.,]\d+)?$")]
    private static partial Regex Number();

    [GeneratedRegex(@"^€/\w+$")]
    private static partial Regex EuroPer();
}

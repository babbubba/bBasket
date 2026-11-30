using System.Globalization;
using System.Text.RegularExpressions;

namespace bBasket.Api.Tests.Experiments;

internal sealed record ReceiptTranscriptDecimal(decimal Value, string SourceId);

internal static class ReceiptTranscriptEvidence
{
    private static readonly Regex DecimalToken = new(
        @"(?<![\p{L}0-9.,+\-−])(?:[-+−][0-9]+(?:[.,][0-9]+)?|[0-9]+(?:[.,][0-9]+)?[-−]?)%?(?![\p{L}0-9.,+\-−%])",
        RegexOptions.CultureInvariant);
    private const NumberStyles DecimalStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

    internal static ReceiptTranscriptFragment[]? Resolve(IReadOnlyDictionary<string, ReceiptTranscriptFragment> fragments,
        IReadOnlyList<string> sourceIds)
    {
        if (sourceIds.Count == 0) return null;

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var sources = new ReceiptTranscriptFragment[sourceIds.Count];
        for (var index = 0; index < sourceIds.Count; index++)
        {
            var id = sourceIds[index];
            if (string.IsNullOrEmpty(id) || !ids.Add(id) || !fragments.TryGetValue(id, out var source)) return null;
            sources[index] = source;
        }
        return sources;
    }

    internal static ReceiptTranscriptDecimal? ReadDecimal(string? raw, IReadOnlyList<ReceiptTranscriptFragment> sources,
        int maxScale, bool allowPercent = false)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var token = raw.Trim();
        if (!allowPercent && token.EndsWith('%')) return null;

        // A single unambiguous source is needed for use as a field's economic evidence.
        var matching = sources.Where(source => DecimalToken.Matches(source.RawText)
            .Any(match => match.ValueSpan.SequenceEqual(token))).Take(2).ToArray();
        if (matching.Length != 1) return null;

        var normalized = token.TrimEnd('%').Replace(',', '.').Replace('−', '-');
        if (normalized.EndsWith('-')) normalized = "-" + normalized[..^1];
        var point = normalized.IndexOf('.');
        if (point >= 0 && normalized.Length - point - 1 > maxScale) return null;
        if (normalized.Count(char.IsAsciiDigit) > 28) return null;
        return decimal.TryParse(normalized, DecimalStyle, CultureInfo.InvariantCulture, out var value)
            ? new ReceiptTranscriptDecimal(value, matching[0].Id) : null;
    }
}

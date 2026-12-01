using System.Globalization;
using System.Text.RegularExpressions;

namespace bBasket.Domain.Catalog;

public enum PrintedDimension { Mass, Volume }

public enum PrintedFormatMatch
{
    /// <summary>The pack carries no comparable quantity, so the printed evidence neither confirms nor contradicts it.</summary>
    NotComparable,
    Matches,
    Conflicts
}

/// <summary>
/// An explicit printed pack quantity, in base units (grams or millilitres). <c>Count</c> and <c>Piece</c> are set for
/// the <c>NxQ</c> form (<c>6x125g</c>: count 6, piece 125, total 750).
/// </summary>
public sealed record PrintedFormatSignal(PrintedDimension Dimension, decimal Total, int? Count, decimal? Piece);

/// <summary>The comparable shape of a catalog pack, as stored on an immutable product format.</summary>
public sealed record PackShape(decimal? NetQuantity, string? NetUnit, decimal? DrainedQuantity, string? DrainedUnit,
    int? PackCount, decimal? QuantityPerPiece);

/// <summary>
/// Small conservative extractor of explicit pack quantities (g, kg, ml, cl, l and the <c>NxQ</c> form) from normalized
/// text. A bare number is never a weight; ambiguous separators (<c>1.000g</c>) are ignored rather than guessed.
/// </summary>
public static partial class PrintedFormatParser
{
    private const decimal Tolerance = 0.001m;

    public static PrintedFormatSignal[] Parse(string normalized) => Extract(normalized).Signals;

    /// <summary>The explicit signals plus the text with those tokens removed (used for the format-free alias key).</summary>
    public static (PrintedFormatSignal[] Signals, string Remainder) Extract(string normalized)
    {
        var signals = new List<PrintedFormatSignal>();
        var withoutMultiples = Multiple().Replace(normalized, match =>
        {
            if (!int.TryParse(match.Groups["count"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) ||
                count is < 2 or > 999 || ToBase(match.Groups["qty"].Value, match.Groups["unit"].Value) is not { } piece)
            {
                return match.Value;
            }

            signals.Add(new PrintedFormatSignal(piece.Dimension, piece.Value * count, count, piece.Value));
            return " ";
        });
        var remainder = Single().Replace(withoutMultiples, match =>
        {
            if (ToBase(match.Groups["qty"].Value, match.Groups["unit"].Value) is not { } total) return match.Value;
            signals.Add(new PrintedFormatSignal(total.Dimension, total.Value, null, null));
            return " ";
        });
        return (signals.Distinct().Take(4).ToArray(), Spaces().Replace(remainder, " ").Trim());
    }

    /// <summary>Compares printed signals with a pack: any matching signal confirms it, otherwise it conflicts.</summary>
    public static PrintedFormatMatch Compare(IReadOnlyList<PrintedFormatSignal> signals, PackShape pack)
    {
        if (signals.Count == 0) return PrintedFormatMatch.NotComparable;
        var totals = new List<(PrintedDimension Dimension, decimal Total)>();
        AddTotal(totals, pack.NetQuantity, pack.NetUnit);
        AddTotal(totals, pack.DrainedQuantity, pack.DrainedUnit);
        decimal? piece = null;
        if (pack.PackCount is { } count && pack.QuantityPerPiece is { } perPiece && pack.NetUnit is { } unit &&
            ToBase(perPiece, unit) is { } converted)
        {
            piece = converted.Value;
            totals.Add((converted.Dimension, converted.Value * count));
        }

        if (totals.Count == 0) return PrintedFormatMatch.NotComparable;
        foreach (var signal in signals)
        {
            if (totals.Any(total => total.Dimension == signal.Dimension && Close(total.Total, signal.Total))) return PrintedFormatMatch.Matches;
            if (signal.Count is { } printedCount && signal.Piece is { } printedPiece && pack.PackCount == printedCount &&
                piece is { } known && Close(known, printedPiece))
            {
                return PrintedFormatMatch.Matches;
            }
        }

        return PrintedFormatMatch.Conflicts;
    }

    private static void AddTotal(List<(PrintedDimension, decimal)> totals, decimal? quantity, string? unit)
    {
        if (quantity is { } value && ToBase(value, unit) is { } converted) totals.Add((converted.Dimension, converted.Value));
    }

    private static bool Close(decimal left, decimal right) => Math.Abs(left - right) <= Tolerance;

    private static BaseQuantity? ToBase(string quantity, string unit)
    {
        var separator = quantity.IndexOfAny(['.', ',']);
        // 1.000g reads either as one gram or as a thousand: refuse to guess for small units.
        if (separator >= 0 && quantity.Length - separator - 1 == 3 && unit is "g" or "gr" or "ml" or "cl") return null;
        return decimal.TryParse(quantity.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            ? ToBase(value, unit) : null;
    }

    private static BaseQuantity? ToBase(decimal quantity, string? unit)
    {
        if (quantity is <= 0 or > 1_000_000m) return null;
        return unit?.Trim().ToLowerInvariant() switch
        {
            "g" or "gr" => new BaseQuantity(PrintedDimension.Mass, quantity),
            "kg" => new BaseQuantity(PrintedDimension.Mass, quantity * 1000m),
            "ml" => new BaseQuantity(PrintedDimension.Volume, quantity),
            "cl" => new BaseQuantity(PrintedDimension.Volume, quantity * 10m),
            "dl" => new BaseQuantity(PrintedDimension.Volume, quantity * 100m),
            "l" or "lt" => new BaseQuantity(PrintedDimension.Volume, quantity * 1000m),
            _ => null
        };
    }

    private readonly record struct BaseQuantity(PrintedDimension Dimension, decimal Value);

    [GeneratedRegex(@"(?<![\p{L}\p{N}.,])(?<count>\d{1,3})\s?x\s?(?<qty>\d+(?:[.,]\d+)?)\s?(?<unit>kg|gr|g|ml|cl|lt|l)(?![\p{L}\p{N}])")]
    private static partial Regex Multiple();

    [GeneratedRegex(@"(?<![\p{L}\p{N}.,])(?<qty>\d+(?:[.,]\d+)?)\s?(?<unit>kg|gr|g|ml|cl|lt|l)(?![\p{L}\p{N}])")]
    private static partial Regex Single();

    [GeneratedRegex(" {2,}")]
    private static partial Regex Spaces();
}

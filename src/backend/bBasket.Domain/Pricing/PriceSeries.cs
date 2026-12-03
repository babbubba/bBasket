namespace bBasket.Domain.Pricing;

/// <summary>
/// The one definition of a comparable price series, shared by the personal price list and the shared market: two prices are on the
/// same trend line only when they have the same comparison identity (the merchandise of the product, or the product itself), basis,
/// denominator unit and currency, and, for a pack price, the same format. This is exactly the criterion of <see cref="PriceComparison"/>.
/// A price that cannot be compared with anything (no verified identity, unknown quantity, a pack price without a format) has no series.
/// The key is opaque to clients: equal keys mean "same series", nothing else may be read from it.
/// </summary>
public static class PriceSeries
{
    public const string Version = "ps1";

    /// <summary>The series key, or null when the price belongs to no comparable series.</summary>
    public static string? Key(Guid? comparisonIdentity, PriceBasis basis, string? currency, Guid? formatId)
    {
        if (comparisonIdentity is not { } identity || identity == Guid.Empty) return null;
        if (currency is not { Length: 3 } code || !code.All(char.IsAsciiLetter)) return null;
        if (basis == PriceBasis.Pack && (formatId is null || formatId == Guid.Empty)) return null;
        var format = basis == PriceBasis.Pack ? ":" + formatId!.Value.ToString("N") : "";
        return $"{Version}:{identity:N}:{basis}:{Unit(basis)}:{code.ToUpperInvariant()}{format}";
    }

    /// <summary>The comparison identity of a product: its merchandise when it has one (as the market compares), else the product.</summary>
    public static Guid ComparisonIdentity(Guid productId, Guid? merchandiseProductId) => merchandiseProductId ?? productId;

    /// <summary>Denominator of a normalized price in a basis: kg, l, pz or pack.</summary>
    public static string Unit(PriceBasis basis) => basis switch
    {
        PriceBasis.NetMass or PriceBasis.DrainedMass => "kg", PriceBasis.Volume => "l", PriceBasis.Item => "pz", _ => "pack"
    };
}

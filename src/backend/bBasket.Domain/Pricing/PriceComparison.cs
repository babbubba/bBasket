using System.Text.Json.Serialization;

namespace bBasket.Domain.Pricing;

/// <summary>
/// Why a set of prices cannot be ordered against each other (the API contract value of <c>comparison.reason</c>; names are stable):
/// NoObservations, PriceUnknown (an observation without a known normalized price), PromotionOutsidePolicy, DifferentMerchandise,
/// IncompatibleCurrency, IncompatibleBasis, PackFormatDiffers (pack prices compare only within the same format).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<PriceNotComparable>))]
public enum PriceNotComparable
{
    NoObservations, PriceUnknown, PromotionOutsidePolicy, DifferentMerchandise, IncompatibleCurrency, IncompatibleBasis, PackFormatDiffers
}

/// <summary>A normalized observation with its merchandise identity (product and, for Pack, format).</summary>
public sealed record PricedObservation(Guid MerchandiseId, Guid? FormatId, PriceNormalization Price);

public sealed record PriceComparisonResult(bool Comparable, PriceNotComparable? Reason, IReadOnlyList<PricedObservation> Ordered);

public static class PriceComparison
{
    /// <summary>Orders ascending by normalized value, only if all observations are mutually comparable.</summary>
    public static PriceComparisonResult Order(IReadOnlyCollection<PricedObservation> observations, PromotionPolicy policy)
    {
        if (observations.Count == 0) return NotComparable(PriceNotComparable.NoObservations);
        foreach (var o in observations)
        {
            if (!o.Price.IsKnown || o.Price.NormalizedValue is null || o.Price.Basis is null)
                return NotComparable(PriceNotComparable.PriceUnknown);
            if (!Allowed(o.Price.Promotion, policy)) return NotComparable(PriceNotComparable.PromotionOutsidePolicy);
        }
        var first = observations.First();
        foreach (var o in observations)
        {
            if (o.MerchandiseId != first.MerchandiseId) return NotComparable(PriceNotComparable.DifferentMerchandise);
            if (!string.Equals(o.Price.Currency, first.Price.Currency, StringComparison.OrdinalIgnoreCase))
                return NotComparable(PriceNotComparable.IncompatibleCurrency);
            if (o.Price.Basis != first.Price.Basis) return NotComparable(PriceNotComparable.IncompatibleBasis);
            if (o.Price.Basis == PriceBasis.Pack && (o.FormatId is null || o.FormatId != first.FormatId))
                return NotComparable(PriceNotComparable.PackFormatDiffers);
        }
        return new PriceComparisonResult(true, null, observations.OrderBy(o => o.Price.NormalizedValue).ToList());
    }

    public static PriceComparisonResult Compare(PricedObservation a, PricedObservation b, PromotionPolicy policy) =>
        Order([a, b], policy);

    // Personal kind here always means the personal discount was separated: the amount is a regular market price.
    private static bool Allowed(PromotionKind kind, PromotionPolicy policy) => policy switch
    {
        PromotionPolicy.RegularOnly => kind is PromotionKind.Regular or PromotionKind.Personal,
        PromotionPolicy.GeneralPromotionOnly => kind == PromotionKind.GeneralPromotion,
        _ => kind is PromotionKind.Regular or PromotionKind.GeneralPromotion or PromotionKind.Personal
    };

    private static PriceComparisonResult NotComparable(PriceNotComparable reason) => new(false, reason, []);
}

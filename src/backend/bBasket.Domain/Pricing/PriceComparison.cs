namespace bBasket.Domain.Pricing;

/// <summary>A normalized observation with its merchandise identity (product and, for Pack, format).</summary>
public sealed record PricedObservation(Guid MerchandiseId, Guid? FormatId, PriceNormalization Price);

public sealed record PriceComparisonResult(bool Comparable, string? Reason, IReadOnlyList<PricedObservation> Ordered);

public static class PriceComparison
{
    /// <summary>Orders ascending by normalized value, only if all observations are mutually comparable.</summary>
    public static PriceComparisonResult Order(IReadOnlyCollection<PricedObservation> observations, PromotionPolicy policy)
    {
        if (observations.Count == 0) return NotComparable("No observations");
        foreach (var o in observations)
        {
            if (!o.Price.IsKnown || o.Price.NormalizedValue is null || o.Price.Basis is null)
                return NotComparable("Observation without a known normalized price");
            if (!Allowed(o.Price.Promotion, policy)) return NotComparable("Promotion kind outside the comparison policy");
        }
        var first = observations.First();
        foreach (var o in observations)
        {
            if (o.MerchandiseId != first.MerchandiseId) return NotComparable("Different merchandise");
            if (!string.Equals(o.Price.Currency, first.Price.Currency, StringComparison.OrdinalIgnoreCase))
                return NotComparable("Incompatible currency");
            if (o.Price.Basis != first.Price.Basis) return NotComparable("Incompatible basis");
            if (o.Price.Basis == PriceBasis.Pack && (o.FormatId is null || o.FormatId != first.FormatId))
                return NotComparable("Pack prices comparable only for the same format");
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

    private static PriceComparisonResult NotComparable(string reason) => new(false, reason, []);
}

namespace bBasket.Domain.Pricing;

public enum PriceUnit { Gram, Kilogram, Milliliter, Centiliter, Liter, Piece }

public enum PriceDimension { Mass, Volume, Count }

/// <summary>Base unit of a normalization denominator. Pack is the sold package itself (no physical quantity).</summary>
public enum BaseUnit { Kilogram, Liter, Piece, Pack }

public enum PriceBasis { NetMass, DrainedMass, Volume, Item, Pack }

public enum PromotionKind { Regular, GeneralPromotion, Personal, Unknown }

public enum PriceLineKind { Product, Return, Service, Deposit }

public enum NormalizationStatus { Known, Unknown, Ineligible }

public enum PromotionPolicy { RegularOnly, GeneralPromotionOnly, AnyLabelled }

public static class PriceUnits
{
    public static PriceDimension DimensionOf(PriceUnit unit) => unit switch
    {
        PriceUnit.Gram or PriceUnit.Kilogram => PriceDimension.Mass,
        PriceUnit.Milliliter or PriceUnit.Centiliter or PriceUnit.Liter => PriceDimension.Volume,
        _ => PriceDimension.Count
    };

    public static BaseUnit BaseOf(PriceDimension dimension) => dimension switch
    {
        PriceDimension.Mass => BaseUnit.Kilogram,
        PriceDimension.Volume => BaseUnit.Liter,
        _ => BaseUnit.Piece
    };

    /// <summary>Converts to kg, L or piece. Mass and volume are never converted into each other.</summary>
    public static decimal ToBase(decimal quantity, PriceUnit unit) => unit switch
    {
        PriceUnit.Gram => quantity / 1000m,
        PriceUnit.Milliliter => quantity / 1000m,
        PriceUnit.Centiliter => quantity / 100m,
        _ => quantity
    };
}

/// <summary>Display rounding only; never feed rounded values back into stored normalization.</summary>
public static class PriceDisplay
{
    public static decimal Round(decimal value, int decimals = 2) =>
        Math.Round(value, decimals, MidpointRounding.AwayFromZero);
}

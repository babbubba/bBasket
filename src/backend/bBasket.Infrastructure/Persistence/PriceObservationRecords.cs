using bBasket.Domain.Pricing;

namespace bBasket.Infrastructure.Persistence;

/// <summary>
/// Shared market price (schema pricing). Global: no workspace, user, receipt, source or exact purchase time. A private
/// source points at it (never the inverse); CreatedAt/UpdatedAt are internal and never exposed. One observation per
/// source/revision/rule: a retry or a re-authorization reuses the same row.
/// </summary>
public sealed class PriceObservation
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public Guid? FormatId { get; set; }
    public Guid StoreId { get; set; }
    public DateOnly LocalDay { get; set; }
    public required string Currency { get; set; }
    public decimal SaleQuantity { get; set; }
    public PriceUnit SaleUnit { get; set; }
    public decimal? PrintedUnitPrice { get; set; }
    /// <summary>Line amount comparable on the market (personal discounts separated), numerator of every derived price.</summary>
    public decimal MarketComparableAmount { get; set; }
    /// <summary>MarketComparableAmount per sale unit (unrounded).</summary>
    public decimal UnitSalePrice { get; set; }
    public PriceAttributionStatus AttributionStatus { get; set; }
    public PromotionKind PromotionKind { get; set; }
    public decimal NormalizedValue { get; set; }
    public PriceBasis Basis { get; set; }
    public decimal Denominator { get; set; }
    public BaseUnit DenominatorUnit { get; set; }
    public decimal? PhysicalTotalQuantity { get; set; }
    public decimal? FormatNetQuantity { get; set; }
    public PriceUnit? FormatNetUnit { get; set; }
    public decimal? FormatDrainedQuantity { get; set; }
    public PriceUnit? FormatDrainedUnit { get; set; }
    public int? FormatPackCount { get; set; }
    public decimal? FormatQuantityPerPiece { get; set; }
    public PriceUnit? FormatPerPieceUnit { get; set; }
    public required string DerivationRuleVersion { get; set; }
    public PriceQuality QualityStatus { get; set; }
    public bool IsActive { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public enum PriceAttributionStatus { Documented, PersonalDiscountSeparated }

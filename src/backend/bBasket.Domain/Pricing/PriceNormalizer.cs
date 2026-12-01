namespace bBasket.Domain.Pricing;

public sealed record PriceLineInput(
    PriceLineKind Kind,
    decimal? SaleQuantity,
    PriceUnit? SaleUnit,
    decimal? PrintedUnitPrice,
    decimal? LineNetAmount,
    string? Currency);

/// <summary>SeparablePersonalDiscount is a positive amount already deducted from the line net; null = not separable.</summary>
public sealed record PriceAttribution(PromotionKind Kind, decimal? SeparablePersonalDiscount = null);

/// <summary>Format snapshot: NetQuantity is the total per sold pack; PackCount x QuantityPerPiece is the alternative representation.</summary>
public sealed record PriceFormatSnapshot(
    decimal? NetQuantity = null,
    PriceUnit? NetUnit = null,
    decimal? DrainedQuantity = null,
    PriceUnit? DrainedUnit = null,
    int? PackCount = null,
    decimal? QuantityPerPiece = null,
    PriceUnit? PerPieceUnit = null);

public sealed record PriceNormalization
{
    public required NormalizationStatus Status { get; init; }
    public string? Reason { get; init; }
    public required string RuleVersion { get; init; }
    public string? Currency { get; init; }
    /// <summary>marketComparableAmount (numerator).</summary>
    public decimal? Numerator { get; init; }
    public decimal? Denominator { get; init; }
    public BaseUnit? DenominatorUnit { get; init; }
    /// <summary>Unrounded; null when the physical (or pack) price is not known.</summary>
    public decimal? NormalizedValue { get; init; }
    public PriceBasis? Basis { get; init; }
    public decimal? SaleQuantity { get; init; }
    public PriceUnit? SaleUnit { get; init; }
    public decimal? UnitSalePrice { get; init; }
    public decimal? PrintedUnitPrice { get; init; }
    public decimal? PhysicalTotalQuantity { get; init; }
    public PromotionKind Promotion { get; init; } = PromotionKind.Unknown;
    public PriceFormatSnapshot? FormatSnapshot { get; init; }
    public bool IsKnown => Status == NormalizationStatus.Known;
}

public static class PriceNormalizer
{
    public const string RuleVersion = "price-norm-v1";

    public static PriceNormalization Normalize(
        PriceLineInput line, PriceAttribution attribution, PriceFormatSnapshot? format, PriceBasis? preferredBasis = null)
        => NormalizeCore(line, attribution, format, preferredBasis);

    public static PriceNormalization NormalizePersonal(PriceLineInput line, PriceFormatSnapshot? format, PriceBasis basis)
        => NormalizeCore(line, null, format, basis);

    private static PriceNormalization NormalizeCore(
        PriceLineInput line, PriceAttribution? attribution, PriceFormatSnapshot? format, PriceBasis? preferredBasis)
    {
        var ctx = new PriceNormalization
        {
            Status = NormalizationStatus.Unknown, RuleVersion = RuleVersion, Currency = line.Currency,
            SaleQuantity = line.SaleQuantity, SaleUnit = line.SaleUnit, PrintedUnitPrice = line.PrintedUnitPrice,
            Promotion = attribution?.Kind ?? PromotionKind.Unknown, FormatSnapshot = format
        };
        if (line.Kind != PriceLineKind.Product)
            return ctx with { Status = NormalizationStatus.Ineligible, Reason = $"{line.Kind} lines are not price observations" };
        if (string.IsNullOrWhiteSpace(line.Currency)) return ctx with { Reason = "Currency unknown" };
        if (line.LineNetAmount is not { } net) return ctx with { Reason = "Price unknown" };
        if (net <= 0) return ctx with { Reason = "Line amount not positive" };
        if (line.SaleQuantity is not { } qty || qty <= 0) return ctx with { Reason = "Sale quantity missing" };
        if (line.SaleUnit is not { } saleUnit) return ctx with { Reason = "Sale unit missing" };

        decimal comparable;
        switch (attribution?.Kind)
        {
            case PromotionKind.Personal when attribution?.SeparablePersonalDiscount is not > 0m:
                return ctx with { Reason = "Personal discount not separable: no market comparable price" };
            case PromotionKind.Unknown:
                return ctx with { Reason = "Attribution unknown: no market comparable price" };
            default:
                comparable = net + (attribution?.SeparablePersonalDiscount is > 0m ? attribution.SeparablePersonalDiscount.Value : 0m);
                break;
        }
        ctx = ctx with { Numerator = comparable, UnitSalePrice = comparable / qty };

        var saleDim = PriceUnits.DimensionOf(saleUnit);
        if (saleDim != PriceDimension.Count)
            return VariableWeight(ctx, comparable, qty, saleUnit, saleDim, preferredBasis);

        // Sold by piece/pack: the format gives the physical content of one sold pack.
        if (format is null)
            return preferredBasis is null or PriceBasis.Pack
                ? Pack(ctx, comparable, qty)
                : ctx with { Reason = "Format unknown: no physical normalized price" };

        var netTotal = NetTotal(format, out var inconsistent);
        if (inconsistent) return ctx with { Reason = "Multipack snapshot inconsistent" };
        var basis = preferredBasis ?? DefaultBasis(netTotal, format);
        switch (basis)
        {
            case PriceBasis.Pack:
                return Pack(ctx, comparable, qty);
            case PriceBasis.DrainedMass:
                if (format.DrainedQuantity is not { } dq || format.DrainedUnit is not { } du
                    || PriceUnits.DimensionOf(du) != PriceDimension.Mass || dq <= 0)
                    return ctx with { Reason = "Drained quantity unknown" };
                return Physical(ctx, comparable, qty * PriceUnits.ToBase(dq, du), BaseUnit.Kilogram, basis);
            case PriceBasis.NetMass:
            case PriceBasis.Volume:
                var dim = basis == PriceBasis.NetMass ? PriceDimension.Mass : PriceDimension.Volume;
                if (netTotal is not { } n || n.Dim != dim || n.Quantity <= 0)
                    return ctx with { Reason = $"Net {dim} quantity unknown in format" };
                return Physical(ctx, comparable, qty * n.Quantity, PriceUnits.BaseOf(dim), basis);
            default: // Item
                decimal? items = netTotal is { Dim: PriceDimension.Count } c ? c.Quantity : format.PackCount;
                if (items is not > 0m) return ctx with { Reason = "Item count unknown in format" };
                return Physical(ctx, comparable, qty * items.Value, BaseUnit.Piece, basis);
        }
    }

    private static PriceNormalization VariableWeight(
        PriceNormalization ctx, decimal comparable, decimal qty, PriceUnit unit, PriceDimension dim, PriceBasis? preferred)
    {
        // Quantity x price/unit is already the line total: the format is never multiplied again.
        var basis = dim == PriceDimension.Mass ? PriceBasis.NetMass : PriceBasis.Volume;
        if (preferred is not null && preferred != basis)
            return ctx with { Reason = $"Basis {preferred} unavailable for variable-weight sale" };
        return Physical(ctx, comparable, PriceUnits.ToBase(qty, unit), PriceUnits.BaseOf(dim), basis);
    }

    private static PriceNormalization Pack(PriceNormalization ctx, decimal comparable, decimal qty) => ctx with
    {
        Status = NormalizationStatus.Known, Basis = PriceBasis.Pack, Denominator = qty, DenominatorUnit = BaseUnit.Pack,
        NormalizedValue = comparable / qty, PhysicalTotalQuantity = null
    };

    private static PriceNormalization Physical(
        PriceNormalization ctx, decimal comparable, decimal total, BaseUnit unit, PriceBasis basis) => ctx with
    {
        Status = NormalizationStatus.Known, Basis = basis, Denominator = total, DenominatorUnit = unit,
        PhysicalTotalQuantity = total, NormalizedValue = comparable / total
    };

    private static PriceBasis DefaultBasis((PriceDimension Dim, decimal Quantity)? net, PriceFormatSnapshot format) => net switch
    {
        { Dim: PriceDimension.Mass } => PriceBasis.NetMass,
        { Dim: PriceDimension.Volume } => PriceBasis.Volume,
        { Dim: PriceDimension.Count } => PriceBasis.Item,
        _ => format.PackCount is > 0 ? PriceBasis.Item : PriceBasis.Pack
    };

    /// <summary>Net total per sold pack: either NetQuantity or PackCount x perPiece, never summed; both must agree.</summary>
    private static (PriceDimension Dim, decimal Quantity)? NetTotal(PriceFormatSnapshot f, out bool inconsistent)
    {
        inconsistent = false;
        (PriceDimension, decimal)? direct = f.NetQuantity is { } nq && f.NetUnit is { } nu
            ? (PriceUnits.DimensionOf(nu), PriceUnits.ToBase(nq, nu)) : null;
        (PriceDimension, decimal)? multi = f.PackCount is > 0 && f.QuantityPerPiece is { } pq && f.PerPieceUnit is { } pu
            ? (PriceUnits.DimensionOf(pu), f.PackCount.Value * PriceUnits.ToBase(pq, pu)) : null;
        if (direct is { } d && multi is { } m && d != m) { inconsistent = true; return null; }
        return direct ?? multi;
    }
}

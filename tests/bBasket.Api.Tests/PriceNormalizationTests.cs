using System.Globalization;
using bBasket.Domain.Pricing;
using Xunit;

namespace bBasket.Api.Tests;

public sealed class PriceNormalizationTests
{
    private static PriceLineInput Line(decimal? qty, PriceUnit? unit, decimal? amount, decimal? printed = null,
        string? currency = "EUR", PriceLineKind kind = PriceLineKind.Product) =>
        new(kind, qty, unit, printed, amount, currency);

    private static readonly PriceAttribution Regular = new(PromotionKind.Regular);

    private static PriceNormalization Pieces(decimal qty, decimal amount, PriceFormatSnapshot? f,
        PriceAttribution? a = null, PriceBasis? basis = null) =>
        PriceNormalizer.Normalize(Line(qty, PriceUnit.Piece, amount), a ?? Regular, f, basis);

    private static readonly PriceFormatSnapshot G400 = new(400m, PriceUnit.Gram);
    private static readonly PriceFormatSnapshot G420 = new(420m, PriceUnit.Gram);

    [Fact]
    public void Six_packs_of_400g_is_1_475_per_kg_exactly()
    {
        var r = Pieces(6, 3.54m, G400);
        Assert.True(r.IsKnown);
        Assert.Equal(PriceBasis.NetMass, r.Basis);
        Assert.Equal(2.4m, r.Denominator);
        Assert.Equal(BaseUnit.Kilogram, r.DenominatorUnit);
        Assert.Equal(1.475m, r.NormalizedValue);
        Assert.Equal(0.59m, r.UnitSalePrice);
        Assert.Equal("price-norm-v1", r.RuleVersion);
        Assert.Equal("EUR", r.Currency);
    }

    [Fact]
    public void Single_420g_pack_is_1_547619_per_kg_full_precision_and_display_rounded()
    {
        var r = Pieces(1, 0.65m, G420);
        Assert.Equal(0.65m / 0.42m, r.NormalizedValue);
        Assert.StartsWith("1.54761904761904", r.NormalizedValue!.Value.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(1.547619m, PriceDisplay.Round(r.NormalizedValue.Value, 6));
    }

    [Fact]
    public void Net_mass_prices_are_comparable_and_ordered()
    {
        var id = Guid.NewGuid();
        var a = new PricedObservation(id, Guid.NewGuid(), Pieces(6, 3.54m, G400));
        var b = new PricedObservation(id, Guid.NewGuid(), Pieces(1, 0.65m, G420));
        var result = PriceComparison.Compare(b, a, PromotionPolicy.RegularOnly);
        Assert.True(result.Comparable);
        Assert.Same(a, result.Ordered[0]);
    }

    [Fact]
    public void Pack_prices_comparable_only_for_same_product_and_format()
    {
        var product = Guid.NewGuid();
        var format = Guid.NewGuid();
        var a = new PricedObservation(product, format, Pieces(1, 0.59m, null));
        var b = new PricedObservation(product, format, Pieces(1, 0.65m, null));
        Assert.Equal(PriceBasis.Pack, a.Price.Basis);
        Assert.Equal(0.59m, a.Price.NormalizedValue);
        Assert.True(PriceComparison.Compare(a, b, PromotionPolicy.RegularOnly).Comparable);

        var otherFormat = b with { FormatId = Guid.NewGuid() };
        Assert.False(PriceComparison.Compare(a, otherFormat, PromotionPolicy.RegularOnly).Comparable);
        var otherProduct = b with { MerchandiseId = Guid.NewGuid() };
        Assert.False(PriceComparison.Compare(a, otherProduct, PromotionPolicy.RegularOnly).Comparable);
        var noFormat = new PricedObservation(product, null, a.Price);
        Assert.False(PriceComparison.Compare(noFormat, noFormat, PromotionPolicy.RegularOnly).Comparable);
    }

    [Fact]
    public void Unknown_format_with_certain_pack_gives_pack_price_and_no_physical_price()
    {
        var r = Pieces(2, 1.18m, null);
        Assert.True(r.IsKnown);
        Assert.Equal(PriceBasis.Pack, r.Basis);
        Assert.Null(r.PhysicalTotalQuantity);
        Assert.Equal(0.59m, r.UnitSalePrice);
        // asking for a physical basis without a format is Unknown, never estimated
        var physical = Pieces(2, 1.18m, null, basis: PriceBasis.NetMass);
        Assert.Equal(NormalizationStatus.Unknown, physical.Status);
        Assert.Null(physical.NormalizedValue);
        Assert.Equal(0.59m, physical.UnitSalePrice);
    }

    [Fact]
    public void Multipack_net_total_or_count_times_piece_gives_same_value_and_never_both_multiplied()
    {
        var total = Pieces(1, 3m, new PriceFormatSnapshot(NetQuantity: 750m, NetUnit: PriceUnit.Gram));
        var perPiece = Pieces(1, 3m, new PriceFormatSnapshot(PackCount: 6, QuantityPerPiece: 125m, PerPieceUnit: PriceUnit.Gram));
        var both = Pieces(1, 3m, new PriceFormatSnapshot(750m, PriceUnit.Gram, PackCount: 6, QuantityPerPiece: 125m, PerPieceUnit: PriceUnit.Gram));
        Assert.Equal(4m, total.NormalizedValue);
        Assert.Equal(4m, perPiece.NormalizedValue);
        Assert.Equal(4m, both.NormalizedValue);
        Assert.Equal(0.75m, both.PhysicalTotalQuantity);
    }

    [Fact]
    public void Inconsistent_multipack_is_unknown()
    {
        var r = Pieces(1, 3m, new PriceFormatSnapshot(800m, PriceUnit.Gram, PackCount: 6, QuantityPerPiece: 125m, PerPieceUnit: PriceUnit.Gram));
        Assert.Equal(NormalizationStatus.Unknown, r.Status);
        Assert.Contains("inconsistent", r.Reason);
        Assert.Null(r.NormalizedValue);
    }

    [Fact]
    public void Variable_weight_is_not_multiplied_by_format_again()
    {
        var r = PriceNormalizer.Normalize(Line(0.732m, PriceUnit.Kilogram, 9.4428m, printed: 12.90m), Regular,
            new PriceFormatSnapshot(500m, PriceUnit.Gram));
        Assert.Equal(12.90m, r.NormalizedValue);
        Assert.Equal(0.732m, r.Denominator);
        Assert.Equal(12.90m, r.UnitSalePrice);
        Assert.Equal(PriceBasis.NetMass, r.Basis);

        var grams = PriceNormalizer.Normalize(Line(732m, PriceUnit.Gram, 9.4428m), Regular, null);
        Assert.Equal(12.90m, grams.NormalizedValue);
    }

    [Fact]
    public void Volume_units_convert_to_litres_and_never_to_mass()
    {
        var r = Pieces(1, 1.50m, new PriceFormatSnapshot(50m, PriceUnit.Centiliter));
        Assert.Equal(PriceBasis.Volume, r.Basis);
        Assert.Equal(3m, r.NormalizedValue);
        var mass = Pieces(1, 1.50m, new PriceFormatSnapshot(50m, PriceUnit.Centiliter), basis: PriceBasis.NetMass);
        Assert.Equal(NormalizationStatus.Unknown, mass.Status);
    }

    [Fact]
    public void Item_basis_for_count_formats_is_not_comparable_with_pack()
    {
        var item = Pieces(1, 3m, new PriceFormatSnapshot(6m, PriceUnit.Piece));
        Assert.Equal(PriceBasis.Item, item.Basis);
        Assert.Equal(0.5m, item.NormalizedValue);
        var product = Guid.NewGuid();
        var pack = Pieces(1, 3m, null);
        var cmp = PriceComparison.Compare(new(product, null, item), new(product, Guid.NewGuid(), pack), PromotionPolicy.RegularOnly);
        Assert.False(cmp.Comparable);
        Assert.Equal(PriceNotComparable.IncompatibleBasis, cmp.Reason);
    }

    [Fact]
    public void Drained_and_net_are_distinct_bases_and_not_compared()
    {
        var f = new PriceFormatSnapshot(300m, PriceUnit.Gram, DrainedQuantity: 200m, DrainedUnit: PriceUnit.Gram);
        var net = Pieces(1, 1m, f);
        var drained = Pieces(1, 1m, f, basis: PriceBasis.DrainedMass);
        Assert.Equal(PriceBasis.NetMass, net.Basis);
        Assert.Equal(PriceBasis.DrainedMass, drained.Basis);
        Assert.Equal(5m, drained.NormalizedValue);
        var p = Guid.NewGuid();
        Assert.False(PriceComparison.Compare(new(p, null, net), new(p, null, drained), PromotionPolicy.RegularOnly).Comparable);
        var noDrained = Pieces(1, 1m, G400, basis: PriceBasis.DrainedMass);
        Assert.Equal(NormalizationStatus.Unknown, noDrained.Status);
    }

    [Fact]
    public void Separable_personal_coupon_is_excluded_from_market_amount()
    {
        var r = Pieces(1, 0.40m, G400, new PriceAttribution(PromotionKind.Personal, 0.25m));
        Assert.True(r.IsKnown);
        Assert.Equal(0.65m, r.Numerator);
        Assert.Equal(PromotionKind.Personal, r.Promotion);
    }

    [Theory]
    [InlineData(PromotionKind.Personal)]
    [InlineData(PromotionKind.Unknown)]
    public void Non_separable_or_unknown_attribution_has_no_market_value(PromotionKind kind)
    {
        var r = Pieces(1, 0.40m, G400, new PriceAttribution(kind));
        Assert.Equal(NormalizationStatus.Unknown, r.Status);
        Assert.Null(r.Numerator);
        Assert.Null(r.NormalizedValue);
        Assert.False(string.IsNullOrEmpty(r.Reason));
    }

    [Fact]
    public void General_promotion_is_kept_and_labelled_and_policy_separates_it()
    {
        var promo = Pieces(1, 0.49m, G400, new PriceAttribution(PromotionKind.GeneralPromotion));
        Assert.Equal(0.49m, promo.Numerator);
        Assert.Equal(PromotionKind.GeneralPromotion, promo.Promotion);
        var p = Guid.NewGuid();
        var regular = Pieces(1, 0.59m, G400);
        Assert.False(PriceComparison.Compare(new(p, null, promo), new(p, null, regular), PromotionPolicy.RegularOnly).Comparable);
        Assert.True(PriceComparison.Compare(new(p, null, promo), new(p, null, regular), PromotionPolicy.AnyLabelled).Comparable);
    }

    [Theory]
    [InlineData(PriceLineKind.Return)]
    [InlineData(PriceLineKind.Service)]
    [InlineData(PriceLineKind.Deposit)]
    public void Returns_services_and_deposits_are_ineligible(PriceLineKind kind)
    {
        var r = PriceNormalizer.Normalize(Line(1, PriceUnit.Piece, 0.59m, kind: kind), Regular, G400);
        Assert.Equal(NormalizationStatus.Ineligible, r.Status);
        Assert.False(string.IsNullOrEmpty(r.Reason));
    }

    [Fact]
    public void Unknown_price_missing_quantity_or_currency_are_unknown_with_reason()
    {
        foreach (var line in new[]
        {
            Line(1, PriceUnit.Piece, null), Line(null, PriceUnit.Piece, 1m), Line(0, PriceUnit.Piece, 1m),
            Line(1, null, 1m), Line(1, PriceUnit.Piece, 1m, currency: null), Line(1, PriceUnit.Piece, -1m)
        })
        {
            var r = PriceNormalizer.Normalize(line, Regular, G400);
            Assert.Equal(NormalizationStatus.Unknown, r.Status);
            Assert.False(string.IsNullOrEmpty(r.Reason));
            Assert.Null(r.NormalizedValue);
        }
    }

    [Fact]
    public void Incompatible_currency_and_unknown_results_are_not_comparable()
    {
        var p = Guid.NewGuid();
        var eur = new PricedObservation(p, null, Pieces(1, 0.65m, G420));
        var usd = new PricedObservation(p, null, PriceNormalizer.Normalize(Line(1, PriceUnit.Piece, 0.65m, currency: "USD"), Regular, G420));
        Assert.Equal(PriceNotComparable.IncompatibleCurrency, PriceComparison.Compare(eur, usd, PromotionPolicy.RegularOnly).Reason);
        var unknown = new PricedObservation(p, null, Pieces(1, 0.65m, G420, new PriceAttribution(PromotionKind.Unknown)));
        Assert.False(PriceComparison.Compare(eur, unknown, PromotionPolicy.AnyLabelled).Comparable);
    }

    /// <summary>Every way prices fail to compare yields a typed reason, and every reason of the contract enum is reachable (R9-L16).</summary>
    [Fact]
    public void Every_not_comparable_outcome_is_a_typed_reason()
    {
        var product = Guid.NewGuid();
        var regular = new PricedObservation(product, null, Pieces(1, 0.65m, G420));
        var usd = new PricedObservation(product, null, PriceNormalizer.Normalize(Line(1, PriceUnit.Piece, 0.65m, currency: "USD"), Regular, G420));
        var unknown = new PricedObservation(product, null, new PriceNormalization { Status = NormalizationStatus.Unknown, RuleVersion = "x" });
        var general = new PricedObservation(product, null, Pieces(1, 0.65m, G420, new PriceAttribution(PromotionKind.GeneralPromotion)));
        var other = new PricedObservation(Guid.NewGuid(), null, Pieces(1, 0.65m, G420));
        var item = new PricedObservation(product, null, Pieces(1, 3m, new PriceFormatSnapshot(6m, PriceUnit.Piece)));
        var pack = new PricedObservation(product, Guid.NewGuid(), Pieces(1, 3m, null));
        var otherPack = new PricedObservation(product, Guid.NewGuid(), Pieces(1, 3m, null));
        var cases = new (PriceComparisonResult Result, PriceNotComparable Expected)[]
        {
            (PriceComparison.Order([], PromotionPolicy.RegularOnly), PriceNotComparable.NoObservations),
            (PriceComparison.Compare(regular, unknown, PromotionPolicy.RegularOnly), PriceNotComparable.PriceUnknown),
            (PriceComparison.Compare(regular, general, PromotionPolicy.RegularOnly), PriceNotComparable.PromotionOutsidePolicy),
            (PriceComparison.Compare(regular, other, PromotionPolicy.RegularOnly), PriceNotComparable.DifferentMerchandise),
            (PriceComparison.Compare(regular, usd, PromotionPolicy.RegularOnly), PriceNotComparable.IncompatibleCurrency),
            (PriceComparison.Compare(item, pack, PromotionPolicy.RegularOnly), PriceNotComparable.IncompatibleBasis),
            (PriceComparison.Compare(pack, otherPack, PromotionPolicy.RegularOnly), PriceNotComparable.PackFormatDiffers)
        };
        Assert.All(cases, row => Assert.Equal((false, (PriceNotComparable?)row.Expected), (row.Result.Comparable, row.Result.Reason)));
        Assert.Equal(Enum.GetValues<PriceNotComparable>().Order(), cases.Select(row => row.Expected).Order());
        // The contract carries the enum name, never free text.
        Assert.Equal("\"PackFormatDiffers\"", System.Text.Json.JsonSerializer.Serialize<PriceNotComparable?>(PriceNotComparable.PackFormatDiffers));
        Assert.Null(PriceComparison.Compare(regular, regular, PromotionPolicy.RegularOnly).Reason);
    }
}
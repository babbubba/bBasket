using System.Data;
using System.Globalization;
using System.Text;
using bBasket.Api.Catalog;
using bBasket.Domain.Pricing;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Market;

internal sealed record MarketPriceFilter(Guid? ProductId, Guid? MerchandiseProductId, Guid? FormatId, Guid? StoreId, Guid? ChainId,
    DateOnly? From, DateOnly? To, string? Currency, string? Basis, string? Promo, string? Quality, string? Order, int? Limit, string? Cursor);

/// <summary>
/// Read side of the shared market: any workspace member, global rows only, allowlisted DTO. An observation is shown only while
/// it is active, its source is Published and its product, store and format are still Verified (defense in depth over the
/// withdrawal the projection performs). Ordering by price exists only when <see cref="PriceComparison"/> accepts the whole
/// filtered set (same merchandise, currency, basis, promo policy and, for pack prices, format).
/// </summary>
internal sealed class MarketQuery(BasketDbContext db)
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 100;

    public async Task<MarketPricesView> PricesAsync(MarketPriceFilter filter, CancellationToken ct)
    {
        if (filter.ProductId is null && filter.MerchandiseProductId is null) throw new CatalogApiException(422, "market_scope_required");
        var limit = filter.Limit ?? DefaultLimit;
        if (limit is < 1 or > MaxLimit) throw new CatalogApiException(422, "invalid_limit");
        var currency = filter.Currency?.Trim().ToUpperInvariant();
        if (currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))) throw new CatalogApiException(422, "invalid_currency");
        PriceBasis? basis = null;
        if (filter.Basis is not null)
            basis = Enum.IsDefined(typeof(PriceBasis), filter.Basis) ? Enum.Parse<PriceBasis>(filter.Basis) : throw new CatalogApiException(422, "invalid_basis");
        PriceQuality? quality = null;
        if (filter.Quality is not null)
            quality = Enum.IsDefined(typeof(PriceQuality), filter.Quality) ? Enum.Parse<PriceQuality>(filter.Quality) : throw new CatalogApiException(422, "invalid_quality");
        var (policy, kinds) = (filter.Promo ?? "Regular") switch
        {
            "Regular" => (PromotionPolicy.RegularOnly, new[] { PromotionKind.Regular, PromotionKind.Personal }),
            "GeneralPromotion" => (PromotionPolicy.GeneralPromotionOnly, new[] { PromotionKind.GeneralPromotion }),
            "Any" => (PromotionPolicy.AnyLabelled, new[] { PromotionKind.Regular, PromotionKind.Personal, PromotionKind.GeneralPromotion }),
            _ => throw new CatalogApiException(422, "invalid_promo")
        };
        var byPrice = (filter.Order ?? "date") switch { "date" => false, "price" => true, _ => throw new CatalogApiException(422, "invalid_order") };
        if (filter.From is { } from && filter.To is { } to && from > to) throw new CatalogApiException(422, "invalid_period");

        var gramToKg = PriceUnits.ToBase(1m, PriceUnit.Gram);
        var query = from o in db.PriceObservations.AsNoTracking()
                    join p in db.CommercialProducts.AsNoTracking() on o.ProductId equals p.Id
                    join s in db.Stores.AsNoTracking() on o.StoreId equals s.Id
                    join c in db.RetailChains.AsNoTracking() on s.ChainId equals c.Id
                    join m in db.MerchandiseProducts.AsNoTracking() on p.MerchandiseProductId equals m.Id into merchandise
                    from m in merchandise.DefaultIfEmpty()
                    where o.IsActive && p.Status == CatalogStatus.Verified && s.IsVerified && kinds.Contains(o.PromotionKind) &&
                        (o.FormatId == null || db.ProductFormats.Any(f => f.Id == o.FormatId && f.Status == CatalogStatus.Verified)) &&
                        db.PriceObservationSources.IgnoreQueryFilters().Any(source => source.ObservationId == o.Id &&
                            source.Status == PriceSourceStatus.Published && db.ContributionAuthorizations.IgnoreQueryFilters().Any(auth =>
                                auth.Id == source.AuthorizationId && auth.IsCurrent && auth.IsAuthorized && auth.ScopeId == null))
                    // The single observation can be read in another compatible basis using its saved snapshot.
                    // A count sale is a sold pack; a variable-weight or volume sale has no pack or drained price.
                    let drained = o.SaleQuantity * o.FormatDrainedQuantity *
                        (o.FormatDrainedUnit == PriceUnit.Gram ? gramToKg : 1m)
                    let itemCount = o.SaleQuantity * o.FormatPackCount
                    let value = basis == null || basis == o.Basis ? o.NormalizedValue :
                        o.SaleUnit != PriceUnit.Piece ? (decimal?)null :
                        basis == PriceBasis.Pack ? o.UnitSalePrice :
                        basis == PriceBasis.DrainedMass && (o.FormatDrainedUnit == PriceUnit.Gram || o.FormatDrainedUnit == PriceUnit.Kilogram) && drained > 0m
                            ? Math.Round(o.MarketComparableAmount / drained!.Value, PricePublicationPolicy.NormalizedPriceScale) :
                        basis == PriceBasis.Item && itemCount > 0m
                            ? Math.Round(o.MarketComparableAmount / itemCount!.Value, PricePublicationPolicy.NormalizedPriceScale) :
                        null
                    where value > 0m && value < PricePublicationPolicy.MarketNumericExclusiveLimit
                    select new Row { Observation = o, Product = p, Store = s, Chain = c, Merchandise = m, Basis = basis ?? o.Basis, Value = value!.Value };
        if (filter.ProductId is { } productId) query = query.Where(row => row.Observation.ProductId == productId);
        if (filter.MerchandiseProductId is { } merchandiseId) query = query.Where(row => row.Product.MerchandiseProductId == merchandiseId);
        if (filter.FormatId is { } formatId) query = query.Where(row => row.Observation.FormatId == formatId);
        if (filter.StoreId is { } storeId) query = query.Where(row => row.Observation.StoreId == storeId);
        if (filter.ChainId is { } chainId) query = query.Where(row => row.Store.ChainId == chainId);
        if (filter.From is { } fromDay) query = query.Where(row => row.Observation.LocalDay >= fromDay);
        if (filter.To is { } toDay) query = query.Where(row => row.Observation.LocalDay <= toDay);
        if (currency is not null) query = query.Where(row => row.Observation.Currency == currency);
        if (quality is { } qualityValue) query = query.Where(row => row.Observation.QualityStatus == qualityValue);

        // The count, comparison and page use the same snapshot even during publication or withdrawal.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var total = await query.CountAsync(ct);
        var comparison = total == 0 ? new MarketComparisonView(false, "No observations") : await CompareAsync(query, policy, ct);
        if (byPrice && total > 0 && !comparison.Comparable) throw new CatalogApiException(422, "not_comparable");

        if (byPrice)
        {
            if (filter.Cursor is not null)
            {
                var (value, id) = Cursor.ReadPrice(filter.Cursor);
                query = query.Where(row => row.Value > value || row.Value == value && row.Observation.Id.CompareTo(id) > 0);
            }
            query = query.OrderBy(row => row.Value).ThenBy(row => row.Observation.Id);
        }
        else
        {
            if (filter.Cursor is not null)
            {
                var (day, id) = Cursor.ReadDate(filter.Cursor);
                query = query.Where(row => row.Observation.LocalDay < day || row.Observation.LocalDay == day && row.Observation.Id.CompareTo(id) > 0);
            }
            query = query.OrderByDescending(row => row.Observation.LocalDay).ThenBy(row => row.Observation.Id);
        }
        var rows = await query.Take(limit + 1).ToListAsync(ct);
        await transaction.CommitAsync(ct);
        var page = rows.Take(limit).ToArray();
        var next = rows.Count > limit
            ? byPrice ? Cursor.WritePrice(page[^1]) : Cursor.WriteDate(page[^1].Observation) : null;
        return new MarketPricesView(page.Select(ToView).ToArray(), total, comparison, next);
    }

    private static async Task<MarketComparisonView> CompareAsync(IQueryable<Row> query, PromotionPolicy policy, CancellationToken ct)
    {
        // Rows with the same comparison keys are interchangeable. A second distinct key always means incompatibility.
        var keys = await query.Select(row => new
        {
            Merchandise = row.Product.MerchandiseProductId ?? row.Product.Id, row.Observation.Currency, row.Basis,
            Format = row.Basis == PriceBasis.Pack ? row.Observation.FormatId : null
        }).Distinct().Take(2).ToListAsync(ct);
        var allowedPromotion = policy == PromotionPolicy.GeneralPromotionOnly ? PromotionKind.GeneralPromotion : PromotionKind.Regular;
        var observations = keys.Select(row => new PricedObservation(row.Merchandise, row.Format, new PriceNormalization
        {
            Status = NormalizationStatus.Known, RuleVersion = PricePublicationPolicy.RuleVersion, Currency = row.Currency,
            NormalizedValue = 1m, Basis = row.Basis, Promotion = allowedPromotion
        })).ToArray();
        var result = PriceComparison.Order(observations, policy);
        return new MarketComparisonView(result.Comparable, result.Reason);
    }

    private static MarketPriceView ToView(Row row)
    {
        var o = row.Observation;
        return new MarketPriceView(o.LocalDay, o.ProductId, row.Product.CanonicalName, o.FormatId, row.Product.MerchandiseProductId,
            row.Merchandise?.CanonicalName, o.StoreId, row.Store.ChainId, row.Chain.CanonicalName, row.Store.City, row.Store.Address,
            o.Currency, Number(o.SaleQuantity, 6), SaleUnitText(o.SaleUnit), Price(o.UnitSalePrice), Number(o.MarketComparableAmount, 4),
            Price(row.Value), row.Basis.ToString(), DenominatorText(row.Basis), o.PromotionKind.ToString(),
            o.QualityStatus.ToString(), o.DerivationRuleVersion, OptionalQuantity(o.FormatNetQuantity), OptionalUnit(o.FormatNetUnit),
            OptionalQuantity(o.FormatDrainedQuantity), OptionalUnit(o.FormatDrainedUnit), o.FormatPackCount,
            OptionalQuantity(o.FormatQuantityPerPiece), OptionalUnit(o.FormatPerPieceUnit));
    }

    private sealed class Row
    {
        public required PriceObservation Observation { get; init; }
        public required CommercialProduct Product { get; init; }
        public required Store Store { get; init; }
        public required RetailChain Chain { get; init; }
        public MerchandiseProduct? Merchandise { get; init; }
        public required PriceBasis Basis { get; init; }
        public required decimal Value { get; init; }
    }

    private static string Number(decimal value, int scale) => value.ToString("F" + scale, CultureInfo.InvariantCulture);
    private static string Price(decimal value) => value.ToString("0.000000####", CultureInfo.InvariantCulture);
    private static string? OptionalQuantity(decimal? value) => value is { } quantity ? Number(quantity, 6) : null;
    private static string? OptionalUnit(PriceUnit? unit) => unit is { } value ? SaleUnitText(value) : null;

    private static string SaleUnitText(PriceUnit unit) => unit switch
    {
        PriceUnit.Gram => "g", PriceUnit.Kilogram => "kg", PriceUnit.Milliliter => "ml", PriceUnit.Centiliter => "cl",
        PriceUnit.Liter => "l", _ => "pz"
    };

    private static string DenominatorText(PriceBasis basis) => basis switch
    {
        PriceBasis.NetMass or PriceBasis.DrainedMass => "kg", PriceBasis.Volume => "l", PriceBasis.Item => "pz", _ => "pack"
    };

    // ---- Owner: status of the workspace's own price sources -------------------------------------------------------

    public async Task<PriceSourcesView> SourcesAsync(string? status, int? limit, string? cursor, CancellationToken ct)
    {
        var take = limit ?? DefaultLimit;
        if (take is < 1 or > 200) throw new CatalogApiException(422, "invalid_limit");
        PriceSourceStatus? wanted = null;
        if (status is not null)
            wanted = Enum.TryParse<PriceSourceStatus>(status, false, out var parsed) && Enum.IsDefined(parsed) ? parsed : throw new CatalogApiException(422, "invalid_status");
        Guid? after = null;
        if (cursor is not null) after = Guid.TryParse(cursor, out var id) ? id : throw new CatalogApiException(422, "invalid_cursor");

        // The persistence filter scopes the query to the caller's workspace: a workspace never sees another one's sources.
        var query = db.PriceObservationSources.AsNoTracking().AsQueryable();
        if (wanted is { } statusValue) query = query.Where(row => row.Status == statusValue);
        if (after is { } afterId) query = query.Where(row => row.Id.CompareTo(afterId) > 0);
        var rows = await query.OrderBy(row => row.Id).Take(take + 1).Select(row => new
        {
            row.Id, row.ReceiptId, row.RevisionId, row.LineIdentityId, row.Status, row.Reason, row.RuleVersion, row.UpdatedAt,
            AuthorizationVersion = db.ContributionAuthorizations.Where(auth => auth.Id == row.AuthorizationId).Select(auth => (long?)auth.Version).FirstOrDefault()
        }).ToListAsync(ct);
        var page = rows.Take(take).Select(row => new PriceSourceView(row.Id, row.ReceiptId, row.RevisionId, row.LineIdentityId, row.Status.ToString(),
            row.Reason, row.RuleVersion, row.AuthorizationVersion, row.Status == PriceSourceStatus.Published, row.UpdatedAt)).ToArray();
        return new PriceSourcesView(page, rows.Count > take ? page[^1].Id.ToString() : null);
    }

    private static class Cursor
    {
        public static string WriteDate(PriceObservation row) => Encode($"d|{row.LocalDay:yyyy-MM-dd}|{row.Id}");
        public static string WritePrice(Row row) => Encode($"p|{row.Value.ToString(CultureInfo.InvariantCulture)}|{row.Observation.Id}");

        public static (DateOnly Day, Guid Id) ReadDate(string cursor)
        {
            var parts = Decode(cursor);
            return parts is ["d", var day, var id] && DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) &&
                Guid.TryParse(id, out var guid) ? (date, guid) : throw new CatalogApiException(422, "invalid_cursor");
        }

        public static (decimal Value, Guid Id) ReadPrice(string cursor)
        {
            var parts = Decode(cursor);
            return parts is ["p", var value, var id] && decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) &&
                Guid.TryParse(id, out var guid) ? (number, guid) : throw new CatalogApiException(422, "invalid_cursor");
        }

        private static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static string[] Decode(string text)
        {
            try
            {
                var padded = text.Replace('-', '+').Replace('_', '/');
                padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
                return Encoding.UTF8.GetString(Convert.FromBase64String(padded)).Split('|');
            }
            catch (FormatException)
            {
                throw new CatalogApiException(422, "invalid_cursor");
            }
        }
    }
}

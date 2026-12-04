using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using bBasket.Api.Market;
using bBasket.Api.Security;
using bBasket.Domain.Pricing;
using bBasket.Infrastructure.Persistence;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

internal static class PersonalPriceEndpoints
{
    /// <summary>Rows read per round when a filter can only be decided in code (promotion yes/unknown, basis).</summary>
    private const int ScanChunk = 200;
    /// <summary>
    /// Rows a single request may read for those filters (R8-L5). When it is spent the page ends where the scan stopped, possibly short or
    /// empty, with a <c>nextCursor</c> at that position: the client continues from there, and no request reads the whole history.
    /// </summary>
    internal const int ScanBudget = 2000;

    public static void MapPersonalPrices(this RouteGroupBuilder api)
    {
        api.MapGet("/prices/personal", ListAsync).RequireAuthorization(BasketPolicies.Workspace)
            .AddEndpointFilter(ReceiptEndpoints.HandleErrorsAsync)
            .WithTags("Spending").WithName("ListPersonalPrices")
            .WithSummary("The workspace's own confirmed purchase lines (active published revisions), regardless of consent, store or catalog identity: realized line net, " +
                "historically applicable units, identity Verified or Unresolved, and the promotion kind (Regular, GeneralPromotion, Personal, Unknown) read like the market " +
                "projection does. A line with an unknown quantity has no unit price. Each price has an opaque seriesKey (the market's series rule) when it can be " +
                "compared; comparable lines have at least one. Text search covers the verified product name and the printed or manual description; a match on an " +
                "Unresolved line is labelled as such and never compared. Filters: productId and formatId on verified products only, basis, promo=yes|no|unknown.")
            .Produces<PersonalPricesView>().ProducesProblem(401).ProducesProblem(403).ProducesProblem(422);
    }

    private static async Task<PersonalPricesView> ListAsync(DateOnly? from, DateOnly? to, string? currency, string? q,
        Guid? productId, Guid? formatId, Guid? storeId, Guid? chainId, string? basis, int? limit, string? cursor, string? identity, string? promo,
        BasketDbContext db, CancellationToken ct)
    {
        if (from > to) throw Invalid("invalid_period");
        currency = currency?.Trim().ToUpperInvariant();
        if (currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper)))
            throw Invalid("invalid_currency");
        if (productId == Guid.Empty || formatId == Guid.Empty || storeId == Guid.Empty || chainId == Guid.Empty)
            throw Invalid("invalid_price_filter");
        var take = limit ?? 25;
        if (take is < 1 or > 100) throw Invalid("invalid_limit");
        var term = q?.Trim().ToLowerInvariant();
        if (term?.Length > 120) throw Invalid("invalid_price_filter");
        bool? wantVerified = identity is null ? null : identity.Trim().ToLowerInvariant() switch
        {
            "verified" => true, "unresolved" => false, _ => throw Invalid("invalid_price_filter")
        };
        // yes = a known promotion (general or personal), no = Regular, unknown = not attributable (PromotionKind Unknown).
        PromotionKind[]? wantPromo = promo is null ? null : promo.Trim().ToLowerInvariant() switch
        {
            "yes" => [PromotionKind.GeneralPromotion, PromotionKind.Personal], "no" => [PromotionKind.Regular],
            "unknown" => [PromotionKind.Unknown], _ => throw Invalid("invalid_price_filter")
        };
        PriceBasis? wantBasis = basis is null ? null
            : Enum.TryParse<PriceBasis>(basis.Trim(), true, out var parsedBasis) && Enum.IsDefined(parsedBasis) && !int.TryParse(basis, out _)
                ? parsedBasis : throw Invalid("invalid_price_filter");
        PersonalCursor? after = cursor is null ? null : ReadCursor(cursor);

        var query =
            from revision in ReceiptHistory.ActiveRevisions(db)
            join line in db.ReceiptLineVersions.AsNoTracking() on revision.Id equals line.RevisionId
            join p in db.CommercialProducts.AsNoTracking() on line.ProductId equals p.Id into products
            from product in products.DefaultIfEmpty()
            join f in db.ProductFormats.AsNoTracking() on line.FormatId equals f.Id into formats
            from format in formats.DefaultIfEmpty()
            join s in db.Stores.AsNoTracking() on revision.StoreId equals s.Id into stores
            from store in stores.DefaultIfEmpty()
            join c in db.RetailChains.AsNoTracking() on store.ChainId equals c.Id into chains
            from chain in chains.DefaultIfEmpty()
            where line.Kind == ReceiptLineKind.Product || line.Kind == ReceiptLineKind.Return || line.Kind == ReceiptLineKind.Unknown
            // SQL side of DiscountFacts (receipt id first, on the snapshot index): a line is Regular exactly when no discount is attached to
            // it and the document has no unattributed discount. Which promotion a discounted line has is decided by the shared builder.
            let lineDiscount = db.EconomicComponents.Any(d => d.ReceiptId == revision.ReceiptId && d.SnapshotId == revision.Id && d.IsPublished &&
                d.Kind == EconomicComponentKind.Discount && (d.Inclusion == EconomicInclusion.IncludedInOther
                    ? db.EconomicComponents.Any(b => b.ReceiptId == revision.ReceiptId && b.SnapshotId == revision.Id && b.IsPublished &&
                        b.Id == d.ParentComponentId && b.Kind == EconomicComponentKind.Base && b.Inclusion == EconomicInclusion.Counted &&
                        b.LineVersionId == line.Id)
                    : d.LineVersionId == line.Id))
            let documentDiscount = db.EconomicComponents.Any(d => d.ReceiptId == revision.ReceiptId && d.SnapshotId == revision.Id && d.IsPublished &&
                d.Kind == EconomicComponentKind.Discount && d.LineVersionId == null && d.Attribution != DiscountAttribution.Personal &&
                d.Inclusion != EconomicInclusion.IncludedInOther)
            select new Row
            {
                Revision = revision, Line = line, Product = product, Format = format, Store = store, Chain = chain,
                Discounted = lineDiscount || documentDiscount,
                IsVerified = product != null && product.Status == CatalogStatus.Verified
            };

        if (from is { } first) query = query.Where(row => row.Revision.PurchaseDate >= first);
        if (to is { } last) query = query.Where(row => row.Revision.PurchaseDate <= last);
        if (currency is not null) query = query.Where(row => row.Revision.Currency == currency);
        // Product and format filters select verified identities only: an unresolved or suspended link is not that product.
        if (productId is { } productFilter) query = query.Where(row => row.IsVerified && row.Line.ProductId == productFilter);
        if (formatId is { } formatFilter) query = query.Where(row => row.IsVerified && row.Line.FormatId == formatFilter);
        if (storeId is { } storeFilter) query = query.Where(row => row.Revision.StoreId == storeFilter);
        if (chainId is { } chainFilter) query = query.Where(row => row.Store!.ChainId == chainFilter);
        if (wantVerified is { } verifiedFilter) query = query.Where(row => row.IsVerified == verifiedFilter);
        if (wantPromo is [PromotionKind.Regular]) query = query.Where(row => !row.Discounted);
        else if (wantPromo is not null) query = query.Where(row => row.Discounted);
        // A basis needs a product line with a known quantity (necessary condition; the normalization decides).
        if (wantBasis is not null)
            query = query.Where(row => row.Line.Kind == ReceiptLineKind.Product && row.Line.QuantitySource != ValueOrigin.Unknown && row.Line.Quantity > 0m);
        if (!string.IsNullOrEmpty(term))
            query = query.Where(row => row.IsVerified && row.Product!.CanonicalName.ToLower().Contains(term) ||
                row.Line.ManualDescription!.ToLower().Contains(term) || row.Line.RawText!.ToLower().Contains(term));

        // Keyset (day, receipt, line identity): stable across pages and across a relink of the receipt (line identities survive it).
        var exactInSql = wantBasis is null && wantPromo is null or [PromotionKind.Regular];
        var found = new List<(PersonalPriceView View, PersonalCursor Position)>();
        var position = after;
        var scanned = 0;
        var exhausted = false;
        var budgetSpent = false;
        while (found.Count <= take)
        {
            var chunk = exactInSql ? take + 1 : Math.Min(ScanChunk, ScanBudget - scanned);
            if (chunk <= 0)
            {
                budgetSpent = true;
                break;
            }
            var window = query;
            if (position is { } at)
                window = window.Where(row => row.Revision.PurchaseDate < at.Day || row.Revision.PurchaseDate == at.Day &&
                    (row.Revision.ReceiptId.CompareTo(at.ReceiptId) < 0 ||
                     row.Revision.ReceiptId == at.ReceiptId && row.Line.LineIdentityId.CompareTo(at.LineId) < 0));
            var rows = await window.OrderByDescending(row => row.Revision.PurchaseDate).ThenByDescending(row => row.Revision.ReceiptId)
                .ThenByDescending(row => row.Line.LineIdentityId).Take(chunk).ToArrayAsync(ct);
            scanned += rows.Length;
            if (rows.Length == 0)
            {
                exhausted = true;
                break;
            }
            var components = await DiscountFacts.LoadAsync(db.EconomicComponents, rows.Select(row => row.Revision.ReceiptId).Distinct().ToArray(),
                rows.Select(row => row.Revision.Id).Distinct().ToArray(), ct);
            foreach (var row in rows)
            {
                // Always the shared builder (the SQL predicate only narrows the rows read): the promotion shown never depends on the filter.
                var promotion = DiscountFacts.For(components[row.Revision.Id], row.Line.Id).Promotion;
                var view = View(row, promotion, wantBasis, term);
                if (wantPromo is not null && !wantPromo.Contains(promotion)) continue;
                if (wantBasis is not null && view.Prices.Length == 0) continue;
                found.Add((view, new PersonalCursor(row.Revision.PurchaseDate, row.Revision.ReceiptId, row.Line.LineIdentityId)));
                if (found.Count > take) break;
            }
            if (found.Count > take) break;
            position = new PersonalCursor(rows[^1].Revision.PurchaseDate, rows[^1].Revision.ReceiptId, rows[^1].Line.LineIdentityId);
            if (rows.Length < chunk)
            {
                exhausted = true;
                break;
            }
        }

        // A full page continues after its last item; a page cut by the scan budget continues after the last row read.
        var resume = found.Count > take ? found[take - 1].Position : budgetSpent && !exhausted ? position : null;
        var next = resume is null ? null : WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(resume));
        return new PersonalPricesView(found.Take(take).Select(row => row.View).ToArray(), next);
    }

    private static PersonalPriceView View(Row row, PromotionKind promotion, PriceBasis? onlyBasis, string? term)
    {
        var (revision, line, format) = (row.Revision, row.Line, row.Format);
        var product = row.IsVerified ? row.Product : null;
        // An unknown quantity (no origin, or none printed) never yields a unit or normalized price: only the line net is shown.
        var quantityKnown = line.QuantitySource != ValueOrigin.Unknown && line.Quantity is > 0m;
        // The line pins the format ID. Superseding a format creates a separate row and leaves its published quantities intact.
        var netQuantity = line.FormatNetQuantity ?? format?.NetQuantity;
        var netUnit = line.FormatNetUnit ?? format?.NetUnit;
        var snapshot = new PriceFormatSnapshot(netQuantity, ReadUnit(netUnit),
            format?.DrainedQuantity, ReadUnit(format?.DrainedUnit), format?.PackCount, format?.QuantityPerPiece, ReadUnit(format?.NetUnit));
        var physical = netQuantity.HasValue || format?.DrainedQuantity is not null || format?.PackCount is not null;
        var applied = new PriceLineInput(PriceLineKind.Product,
            line.Quantity, ReadUnit(line.SaleUnit), line.PrintedUnitPrice, line.NetAmount, revision.Currency);
        var identity = product is null ? null : (Guid?)PriceSeries.ComparisonIdentity(product.Id, product.MerchandiseProductId);
        var prices = line.Kind != ReceiptLineKind.Product || !quantityKnown ? [] :
            (onlyBasis is { } wanted ? [wanted] : Enum.GetValues<PriceBasis>())
                .Select(basis => PriceNormalizer.NormalizePersonal(applied, physical ? snapshot : null, basis))
                .Where(normalized => normalized.IsKnown)
                .Select(normalized => new PersonalUnitPriceView(normalized.Basis!.Value.ToString(), Format(normalized.NormalizedValue)!,
                    PriceSeries.Unit(normalized.Basis!.Value), PriceContracts.Series(normalized.Basis!.Value),
                    PriceSeries.Key(identity, normalized.Basis!.Value, revision.Currency, line.FormatId))).ToArray();
        var printed = line.ManualDescription ?? line.RawText;
        PersonalPriceMatch? matchedOn = string.IsNullOrEmpty(term) ? null
            : product is not null && product.CanonicalName.Contains(term, StringComparison.OrdinalIgnoreCase) ? PersonalPriceMatch.ProductName
            : PersonalPriceMatch.PrintedText;
        var comparable = prices.Any(price => price.SeriesKey is not null);
        PersonalPriceNotComparable? reason = comparable ? null
            : line.Kind != ReceiptLineKind.Product ? PersonalPriceNotComparable.NotAProductLine
            : product is null ? PersonalPriceNotComparable.IdentityUnresolved
            : !quantityKnown ? PersonalPriceNotComparable.QuantityUnknown
            : PersonalPriceNotComparable.NoNormalizedPrice;
        return new PersonalPriceView(revision.ReceiptId, line.LineIdentityId, revision.PurchaseDate, revision.Currency,
            product?.CanonicalName ?? printed, line.Kind.ToString(), row.Chain?.CanonicalName,
            row.Store?.Address, row.Store?.City, revision.MerchantName, line.SaleUnit, quantityKnown ? Format(line.Quantity) : null,
            ReceiptInput.Format(line.NetAmount, 2), Format(line.ManualUnitPrice ?? line.PrintedUnitPrice), prices,
            new PersonalFormatView(Format(netQuantity), netUnit, Format(format?.DrainedQuantity), format?.DrainedUnit,
                format?.PackCount, Format(format?.QuantityPerPiece), format?.NetUnit),
            revision.Id, product?.Id, product?.CanonicalName, line.FormatId, revision.StoreId,
            row.Store?.ChainId, printed, product is null ? PersonalPriceIdentity.Unresolved : PersonalPriceIdentity.Verified, matchedOn,
            PriceContracts.Promotion(promotion), line.QuantitySource.ToString(), comparable, reason);
    }

    private static string? Format(decimal? value) => value?.ToString("0.##########", CultureInfo.InvariantCulture);

    private static PriceUnit? ReadUnit(string? unit) => PriceUnitParser.TryParse(unit, out var parsed) ? parsed : null;

    private static ReceiptApiException Invalid(string code) => new(422, code);

    private static PersonalCursor ReadCursor(string value)
    {
        if (value.Length <= 192)
        {
            try
            {
                if (JsonSerializer.Deserialize<PersonalCursor>(WebEncoders.Base64UrlDecode(value)) is { } cursor &&
                    cursor.Day != default && cursor.ReceiptId != Guid.Empty && cursor.LineId != Guid.Empty)
                    return cursor;
            }
            catch (Exception exception) when (exception is FormatException or JsonException) { }
        }
        throw Invalid("invalid_price_cursor");
    }

    private sealed record PersonalCursor(DateOnly Day, Guid ReceiptId, Guid LineId);

    private sealed class Row
    {
        public required ReceiptRevision Revision { get; init; }
        public required ReceiptLineVersion Line { get; init; }
        public CommercialProduct? Product { get; init; }
        public ProductFormat? Format { get; init; }
        public Store? Store { get; init; }
        public RetailChain? Chain { get; init; }
        public bool Discounted { get; init; }
        public bool IsVerified { get; init; }
    }
}

[JsonConverter(typeof(JsonStringEnumConverter<PersonalPriceIdentity>))]
internal enum PersonalPriceIdentity { Verified, Unresolved }

[JsonConverter(typeof(JsonStringEnumConverter<PersonalPriceMatch>))]
internal enum PersonalPriceMatch { ProductName, PrintedText }

/// <summary>Why a line has no comparable price: not a product line, no verified product, unknown quantity, or no price on any series.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PersonalPriceNotComparable>))]
internal enum PersonalPriceNotComparable { NotAProductLine, IdentityUnresolved, QuantityUnknown, NoNormalizedPrice }

internal sealed record PersonalPricesView(PersonalPriceView[] Items, string? NextCursor);

/// <summary>
/// One own purchase line. <c>LineNet</c> is always shown when known; <c>SaleQuantity</c> and <c>Prices</c> only when the quantity is known
/// (<c>QuantityOrigin</c> not Unknown). <c>Promotion</c> is the promotion kind of the line as the market projection reads it.
/// <c>Comparable</c> is true when at least one price has a <c>SeriesKey</c>; otherwise <c>ComparableReason</c> says why.
/// </summary>
internal sealed record PersonalPriceView(Guid ReceiptId, Guid LineId, DateOnly Date, string Currency, string? Name, string Kind,
    string? Chain, string? StoreAddress, string? StoreCity, string? PrintedMerchant, string? SaleUnit, string? SaleQuantity,
    string? LineNet, string? RecordedUnitPrice, PersonalUnitPriceView[] Prices, PersonalFormatView Format,
    Guid RevisionId, Guid? ProductId, string? ProductName, Guid? FormatId, Guid? StoreId, Guid? ChainId, string? PrintedDescription,
    PersonalPriceIdentity Identity, PersonalPriceMatch? MatchedOn, PricePromotion Promotion, string QuantityOrigin, bool Comparable,
    PersonalPriceNotComparable? ComparableReason);

/// <summary>
/// A normalized price of the line in one basis. <c>Unit</c> is the denominator (kg, l, pz or pack). <c>SeriesKey</c> is the opaque key of
/// its trend series (same rule as the market's: comparison identity, basis, unit, currency and, for Pack, format), null when the price can be
/// compared with nothing (unresolved identity, pack price without format); <c>SeriesBasis</c> is the basis as an enum.
/// </summary>
internal sealed record PersonalUnitPriceView(string Basis, string Amount, string Unit, PriceSeriesBasis SeriesBasis, string? SeriesKey);
internal sealed record PersonalFormatView(string? NetQuantity, string? NetUnit, string? DrainedQuantity, string? DrainedUnit,
    int? PackCount, string? PerPieceQuantity, string? PerPieceUnit);

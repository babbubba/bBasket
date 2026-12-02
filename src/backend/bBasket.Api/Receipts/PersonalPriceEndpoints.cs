using System.Globalization;
using System.Text.Json;
using bBasket.Api.Market;
using bBasket.Api.Security;
using bBasket.Domain.Pricing;
using bBasket.Infrastructure.Persistence;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

internal static class PersonalPriceEndpoints
{
    public static void MapPersonalPrices(this RouteGroupBuilder api)
    {
        api.MapGet("/prices/personal", ListAsync).RequireAuthorization(BasketPolicies.Workspace)
            .AddEndpointFilter(ReceiptEndpoints.HandleErrorsAsync)
            .WithTags("Spending").WithName("ListPersonalPrices")
            .WithSummary("The workspace's own confirmed purchase lines (active published revisions), regardless of consent, store or catalog identity: realized line net, historically applicable units, " +
                "identity Verified or Unresolved, and promotion where known. Text search covers the verified product name and the printed or manual description; a match on an Unresolved line is labelled as such and never compared.")
            .Produces<PersonalPricesView>().ProducesProblem(400).ProducesProblem(401).ProducesProblem(403);
    }

    private static async Task<PersonalPricesView> ListAsync(DateOnly? from, DateOnly? to, string? currency, string? q,
        Guid? productId, Guid? storeId, Guid? chainId, int? limit, string? cursor, string? identity, string? promo,
        BasketDbContext db, CancellationToken ct)
    {
        if (from > to) throw new ReceiptApiException(400, "invalid_period");
        currency = currency?.Trim().ToUpperInvariant();
        if (currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper)))
            throw new ReceiptApiException(400, "invalid_currency");
        if (productId == Guid.Empty || storeId == Guid.Empty || chainId == Guid.Empty)
            throw new ReceiptApiException(400, "invalid_price_filter");
        var take = limit ?? 25;
        if (take is < 1 or > 100) throw new ReceiptApiException(400, "invalid_limit");
        var term = q?.Trim().ToLowerInvariant();
        if (term?.Length > 120) throw new ReceiptApiException(400, "invalid_price_filter");
        bool? wantVerified = identity is null ? null : identity.Trim().ToLowerInvariant() switch
        {
            "verified" => true, "unresolved" => false, _ => throw new ReceiptApiException(400, "invalid_price_filter")
        };
        bool? wantPromo = promo is null ? null : promo.Trim().ToLowerInvariant() switch
        {
            "yes" => true, "no" => false, _ => throw new ReceiptApiException(400, "invalid_price_filter")
        };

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
            // Promotion where known: a discount component on this line (directly or through its base component) is a promotion;
            // none on the line and no document discount that cannot be attributed to a line is "no promotion"; otherwise unknown.
            let lineDiscount = db.EconomicComponents.Any(c => c.SnapshotId == revision.Id && c.IsPublished &&
                c.Kind == EconomicComponentKind.Discount && (c.LineVersionId == line.Id ||
                    db.EconomicComponents.Any(b => b.Id == c.ParentComponentId && b.LineVersionId == line.Id)))
            let unattributedDiscount = db.EconomicComponents.Any(c => c.SnapshotId == revision.Id && c.IsPublished &&
                c.Kind == EconomicComponentKind.Discount && c.LineVersionId == null && c.ParentComponentId == null)
            select new
            {
                Revision = revision, Line = line, Product = product, Format = format, Store = store, Chain = chain,
                LineDiscount = lineDiscount, UnattributedDiscount = unattributedDiscount,
                IsVerified = product != null && product.Status == CatalogStatus.Verified
            };

        if (from is { } first) query = query.Where(row => row.Revision.PurchaseDate >= first);
        if (to is { } last) query = query.Where(row => row.Revision.PurchaseDate <= last);
        if (currency is not null) query = query.Where(row => row.Revision.Currency == currency);
        if (productId is { } productFilter) query = query.Where(row => row.Line.ProductId == productFilter);
        if (storeId is { } storeFilter) query = query.Where(row => row.Revision.StoreId == storeFilter);
        if (chainId is { } chainFilter) query = query.Where(row => row.Store.ChainId == chainFilter);
        if (wantVerified is { } verifiedFilter) query = query.Where(row => row.IsVerified == verifiedFilter);
        if (wantPromo == true) query = query.Where(row => row.LineDiscount);
        if (wantPromo == false) query = query.Where(row => !row.LineDiscount && !row.UnattributedDiscount);
        if (!string.IsNullOrEmpty(term))
            query = query.Where(row => row.IsVerified && row.Product.CanonicalName.ToLower().Contains(term) ||
                row.Line.ManualDescription!.ToLower().Contains(term) || row.Line.RawText!.ToLower().Contains(term));
        if (cursor is not null)
        {
            var after = ReadCursor(cursor);
            query = query.Where(row => row.Revision.PurchaseDate < after.Day ||
                row.Revision.PurchaseDate == after.Day && row.Line.Id.CompareTo(after.LineId) < 0);
        }

        var rows = await query.OrderByDescending(row => row.Revision.PurchaseDate).ThenByDescending(row => row.Line.Id)
            .Take(take + 1).ToArrayAsync(ct);
        var items = rows.Take(take).Select(row => View(row.Revision, row.Line, row.IsVerified ? row.Product : null, row.Format,
            row.Store, row.Chain, row.LineDiscount, row.UnattributedDiscount, term)).ToArray();
        var next = rows.Length > take ? WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(
            new PersonalCursor(rows[take - 1].Revision.PurchaseDate, rows[take - 1].Line.Id))) : null;
        return new PersonalPricesView(items, next);
    }

    private static PersonalPriceView View(ReceiptRevision revision, ReceiptLineVersion line, CommercialProduct? product,
        ProductFormat? format, Store? store, RetailChain? chain, bool lineDiscount,
        bool unattributedDiscount, string? term)
    {
        // The line pins the format ID. Superseding a format creates a separate row and leaves its published quantities intact.
        var netQuantity = line.FormatNetQuantity ?? format?.NetQuantity;
        var netUnit = line.FormatNetUnit ?? format?.NetUnit;
        var snapshot = new PriceFormatSnapshot(netQuantity, ReadUnit(netUnit),
            format?.DrainedQuantity, ReadUnit(format?.DrainedUnit), format?.PackCount, format?.QuantityPerPiece, ReadUnit(format?.NetUnit));
        var physical = netQuantity.HasValue || format?.DrainedQuantity is not null || format?.PackCount is not null;
        var applied = new PriceLineInput(PriceLineKind.Product,
            line.Quantity, ReadUnit(line.SaleUnit), line.PrintedUnitPrice, line.NetAmount, revision.Currency);
        var prices = line.Kind != ReceiptLineKind.Product ? [] :
            Enum.GetValues<PriceBasis>().Select(basis => PriceNormalizer.NormalizePersonal(applied, physical ? snapshot : null, basis))
                .Where(normalized => normalized.IsKnown)
                .Select(normalized => new PersonalUnitPriceView(normalized.Basis!.Value.ToString(), Format(normalized.NormalizedValue)!,
                    MarketQuery.DenominatorText(normalized.Basis!.Value))).ToArray();
        var printed = line.ManualDescription ?? line.RawText;
        var identity = product is null ? "Unresolved" : "Verified";
        var matchedOn = string.IsNullOrEmpty(term) ? null
            : product is not null && product.CanonicalName.Contains(term, StringComparison.OrdinalIgnoreCase) ? "ProductName" : "PrintedText";
        var comparable = line.Kind == ReceiptLineKind.Product && product is not null && prices.Length > 0;
        var reason = comparable ? null : line.Kind != ReceiptLineKind.Product ? "NotAProductLine"
            : product is null ? "IdentityUnresolved" : "NoNormalizedPrice";
        return new PersonalPriceView(revision.ReceiptId, line.LineIdentityId, revision.PurchaseDate, revision.Currency,
            product?.CanonicalName ?? printed, line.Kind.ToString(), chain?.CanonicalName,
            store?.Address, store?.City, revision.MerchantName, line.SaleUnit, Format(line.Quantity),
            ReceiptInput.Format(line.NetAmount, 2), Format(line.ManualUnitPrice ?? line.PrintedUnitPrice), prices,
            new PersonalFormatView(Format(netQuantity), netUnit, Format(format?.DrainedQuantity), format?.DrainedUnit,
                format?.PackCount, Format(format?.QuantityPerPiece), format?.NetUnit),
            revision.Id, product?.Id, product?.CanonicalName, line.FormatId, revision.StoreId,
            store?.ChainId, printed, identity, matchedOn, lineDiscount ? "Discounted" : unattributedDiscount ? "Unknown" : "None",
            line.QuantitySource.ToString(), comparable, reason);
    }

    private static string? Format(decimal? value) => value?.ToString("0.##########", CultureInfo.InvariantCulture);

    private static PriceUnit? ReadUnit(string? unit) => unit?.Trim().ToLowerInvariant() switch
    {
        "g" or "gr" or "gram" or "grams" or "grammi" => PriceUnit.Gram,
        "kg" or "kilo" or "kilogram" or "kilograms" or "chilo" or "chilogrammi" => PriceUnit.Kilogram,
        "ml" or "milliliter" or "millilitri" => PriceUnit.Milliliter,
        "cl" or "centiliter" or "centilitri" => PriceUnit.Centiliter,
        "l" or "lt" or "liter" or "litre" or "litri" or "litro" => PriceUnit.Liter,
        "pz" or "pc" or "pcs" or "piece" or "pieces" or "pezzo" or "pezzi" or "n" or "nr" or "unit" or "unita" => PriceUnit.Piece,
        _ => null
    };

    private static PersonalCursor ReadCursor(string value)
    {
        if (value.Length <= 192)
        {
            try
            {
                if (JsonSerializer.Deserialize<PersonalCursor>(WebEncoders.Base64UrlDecode(value)) is { } cursor &&
                    cursor.Day != default && cursor.LineId != Guid.Empty)
                    return cursor;
            }
            catch (Exception exception) when (exception is FormatException or JsonException) { }
        }
        throw new ReceiptApiException(400, "invalid_price_cursor");
    }

    private sealed record PersonalCursor(DateOnly Day, Guid LineId);
}

internal sealed record PersonalPricesView(PersonalPriceView[] Items, string? NextCursor);
internal sealed record PersonalPriceView(Guid ReceiptId, Guid LineId, DateOnly Date, string Currency, string? Name, string Kind,
    string? Chain, string? StoreAddress, string? StoreCity, string? PrintedMerchant, string? SaleUnit, string? SaleQuantity,
    string? LineNet, string? RecordedUnitPrice, PersonalUnitPriceView[] Prices, PersonalFormatView Format,
    Guid RevisionId, Guid? ProductId, string? ProductName, Guid? FormatId, Guid? StoreId, Guid? ChainId, string? PrintedDescription,
    string Identity, string? MatchedOn, string Promotion, string QuantityOrigin, bool Comparable, string? ComparableReason);
/// <summary><c>Unit</c> is the denominator of <c>Amount</c> (kg, l, pz or pack): a trend series is one (product, basis, unit, currency).</summary>
internal sealed record PersonalUnitPriceView(string Basis, string Amount, string Unit);
internal sealed record PersonalFormatView(string? NetQuantity, string? NetUnit, string? DrainedQuantity, string? DrainedUnit,
    int? PackCount, string? PerPieceQuantity, string? PerPieceUnit);

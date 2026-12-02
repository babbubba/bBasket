using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Resolution;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

/// <summary>
/// Anti-duplicate rules of the retailer records (X4), shared by the proposal approval and the curator's direct writes: a chain is
/// found by normalized name or alias inside its country, a legal entity by VAT (per country) or, without VAT, by normalized name,
/// a store by chain plus verified code, or (without a code) chain plus the address-norm-v1 key. A second record with the same keys is never created.
/// An ambiguous match (several existing records) or a code that collides with another store at the same address is a 409 that the
/// curator resolves by mapping the item to the intended record.
/// </summary>
internal static class RetailerApproval
{
    /// <summary>Advisory lock (one global catalog writer at a time) that makes the check-then-insert of these keys safe.</summary>
    public const string LockKey = "retailer-catalog";

    public static async Task<Guid?> FindExistingAsync(BasketDbContext db, object payload, Func<PayloadRef?, Guid?> resolve, CancellationToken ct)
    {
        switch (payload)
        {
            case ChainPayload chain:
                return await FindChainAsync(db, chain.Country, [chain.NormalizedName, .. chain.Aliases], null, ct);
            case LegalEntityPayload legal:
                return await FindLegalEntityAsync(db, legal.Country, legal.VatNumber, legal.NormalizedName, ct);
            case StorePayload store:
                return await FindStoreAsync(db, resolve(store.Chain)!.Value, store.StoreCode, AddressNormalizer.Normalize(store.Address),
                    store.PostalCode, null, ct);
            default:
                return null;
        }
    }

    /// <summary>The existing chain that already answers to one of the normalized names (not the chain <paramref name="except"/>), or null.</summary>
    public static async Task<Guid?> FindChainAsync(BasketDbContext db, string country, IEnumerable<string> keys, Guid? except, CancellationToken ct)
    {
        var found = new HashSet<Guid>();
        foreach (var key in keys.Distinct(StringComparer.Ordinal))
            foreach (var id in await ChainLookup.FindAsync(db, key, country, ct)) if (id != except) found.Add(id);
        return found.Count switch
        {
            0 => null,
            1 => found.Single(),
            _ => throw new CatalogApiException(409, "retailer_match_ambiguous")
        };
    }

    public static async Task<Guid?> FindLegalEntityAsync(BasketDbContext db, string country, string? vat, string normalizedName, CancellationToken ct)
    {
        if (vat is not null)
        {
            // VAT is unique per country: the same VAT is the same legal entity, whatever name is printed.
            return await db.RetailerLegalEntities.AsNoTracking().Where(row => row.Country == country && row.VatNumber == vat)
                .Select(row => (Guid?)row.Id).SingleOrDefaultAsync(ct);
        }
        var first = normalizedName.Split(' ')[0];
        var rows = await db.RetailerLegalEntities.AsNoTracking().Where(row => row.Country == country && row.VatNumber == null &&
                EF.Functions.ILike(row.LegalName, RetailerText.LikePattern(first), "\\"))
            .OrderBy(row => row.Id).Select(row => new { row.Id, row.LegalName }).Take(200).ToArrayAsync(ct);
        var same = rows.Where(row => RetailerText.Key(row.LegalName, 240) == normalizedName).Select(row => row.Id).ToArray();
        return same.Length switch { 0 => null, 1 => same[0], _ => throw new CatalogApiException(409, "retailer_match_ambiguous") };
    }

    public static async Task<Guid?> FindStoreAsync(BasketDbContext db, Guid chainId, string? code, string? addressKey, string? postalCode,
        Guid? except, CancellationToken ct)
    {
        if (code is not null)
        {
            var byCode = await db.Stores.AsNoTracking().Where(row => row.ChainId == chainId && row.VerifiedStoreCode == code && row.Id != except)
                .Select(row => (Guid?)row.Id).SingleOrDefaultAsync(ct);
            if (byCode is not null) return byCode;
        }
        if (addressKey is null) return null;
        var sameAddress = await db.Stores.AsNoTracking().Where(row => row.ChainId == chainId && row.NormalizedAddress == addressKey &&
                row.Id != except && (postalCode == null || row.PostalCode == null || row.PostalCode == postalCode))
            .OrderBy(row => row.Id).Select(row => new { row.Id, row.VerifiedStoreCode }).Take(50).ToArrayAsync(ct);
        if (code is not null)
        {
            // A different verified code at the same address is another store (the resolver then offers both as candidates). A store
            // of that address with no code yet may be this very store: a curator decides (map to it, or edit it), we never guess.
            return sameAddress.Any(row => row.VerifiedStoreCode is null) ? throw new CatalogApiException(409, "store_address_conflict") : null;
        }
        if (sameAddress.Length == 0) return null;
        return sameAddress.Length == 1 ? sameAddress[0].Id : throw new CatalogApiException(409, "retailer_match_ambiguous");
    }
}

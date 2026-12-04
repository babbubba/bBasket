using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Resolution;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

/// <summary>
/// Anti-duplicate rules of the retailer records (X4), shared by the proposal approval and the curator's direct writes. Every lookup is
/// an equality on persisted, indexed keys and sees records of any status (a suspended record still owns its keys):
/// <list type="bullet">
/// <item>chain: the exact normalized canonical name inside its country is the same chain (reused); a chain found only through a
/// banner alias (either side) is never reused automatically: 409 <c>retail_chain_alias_match</c> with the candidate ids, and the
/// curator maps the item (<c>mappings[].reuseCanonicalId</c>) or rejects it;</item>
/// <item>legal entity: VAT per country, or without VAT the exact normalized legal name;</item>
/// <item>store: chain plus verified code, or (without a code) chain plus the address-norm-v1 key (street and civic) and a compatible
/// postal code.</item>
/// </list>
/// Several matches are a 409 <c>retailer_match_ambiguous</c>; a new code at an address held by a store without a code is a 409
/// <c>store_address_conflict</c>. Conflicts carry <c>key</c> (the proposal item) and <c>candidateIds</c>.
/// </summary>
internal static class RetailerApproval
{
    /// <summary>Advisory lock (one global catalog writer at a time) that makes the check-then-insert of these keys safe.</summary>
    public const string LockKey = "retailer-catalog";

    public static async Task<Guid?> FindExistingAsync(BasketDbContext db, string itemKey, object payload, Func<PayloadRef?, Guid?> resolve,
        CancellationToken ct)
    {
        switch (payload)
        {
            case ChainPayload chain:
                var exact = await ChainLookup.FindByKindAsync(db, chain.NormalizedName, chain.Country, verifiedOnly: false, ct);
                var others = (await MatchingChainsAsync(db, chain.Country, [chain.NormalizedName, .. chain.Aliases], null, ct))
                    .Except(exact.ByName).ToArray();
                if (exact.ByName.Length == 1 && others.Length == 0) return exact.ByName[0];
                if (exact.ByName.Length == 0 && others.Length == 0) return null;
                // Only the exact name is the same chain; a shared banner alias may be another chain of the same group.
                throw Conflict(exact.ByName.Length == 0 ? "retail_chain_alias_match" : "retailer_match_ambiguous", itemKey, [.. exact.ByName, .. others]);
            case LegalEntityPayload legal:
                return await FindLegalEntityAsync(db, itemKey, legal.Country, legal.VatNumber, legal.NormalizedName, ct);
            case StorePayload store:
                return await FindStoreAsync(db, itemKey, resolve(store.Chain)!.Value, store.StoreCode, AddressNormalizer.Normalize(store.Address),
                    store.PostalCode, null, ct);
            default:
                return null;
        }
    }

    /// <summary>Every chain of the country (any status) that answers to one of the keys by normalized name or alias, except <paramref name="except"/>.</summary>
    public static async Task<Guid[]> MatchingChainsAsync(BasketDbContext db, string country, IEnumerable<string> keys, Guid? except, CancellationToken ct)
    {
        var found = new SortedSet<Guid>();
        foreach (var key in keys.Distinct(StringComparer.Ordinal))
            foreach (var id in await ChainLookup.FindAsync(db, key, country, verifiedOnly: false, ct)) if (id != except) found.Add(id);
        return found.ToArray();
    }

    public static async Task<Guid?> FindLegalEntityAsync(BasketDbContext db, string? itemKey, string country, string? vat, string normalizedName,
        CancellationToken ct)
    {
        if (vat is not null)
        {
            // VAT is unique per country: the same VAT is the same legal entity, whatever name is printed.
            return await db.RetailerLegalEntities.AsNoTracking().Where(row => row.Country == country && row.VatNumber == vat)
                .Select(row => (Guid?)row.Id).SingleOrDefaultAsync(ct);
        }
        var same = await db.RetailerLegalEntities.AsNoTracking().Where(row => row.Country == country && row.VatNumber == null &&
                row.NormalizedName == normalizedName).OrderBy(row => row.Id).Select(row => row.Id).Take(10).ToArrayAsync(ct);
        return same.Length switch { 0 => null, 1 => same[0], _ => throw Conflict("retailer_match_ambiguous", itemKey, same) };
    }

    public static async Task<Guid?> FindStoreAsync(BasketDbContext db, string? itemKey, Guid chainId, string? code, string? addressKey,
        string? postalCode, Guid? except, CancellationToken ct)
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
            var uncoded = sameAddress.Where(row => row.VerifiedStoreCode is null).Select(row => row.Id).ToArray();
            return uncoded.Length > 0 ? throw Conflict("store_address_conflict", itemKey, uncoded) : null;
        }
        if (sameAddress.Length == 0) return null;
        return sameAddress.Length == 1 ? sameAddress[0].Id : throw Conflict("retailer_match_ambiguous", itemKey, sameAddress.Select(row => row.Id).ToArray());
    }

    private static CatalogApiException Conflict(string code, string? itemKey, Guid[] candidates)
        => new(409, code, new Dictionary<string, object?> { ["key"] = itemKey, ["candidateIds"] = candidates });
}

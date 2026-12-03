using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Resolution;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

/// <summary>
/// A store can be attached to a receipt (draft PATCH or published-revision store relink) only inside the chain the document is already
/// known to belong to: the chain of its current store, and the single Verified chain its printed merchant name resolves to. A store of
/// another chain would attribute the receipt's shared prices to the wrong chain, so it is refused (422 <c>store_chain_mismatch</c>).
/// When the document has no known chain the owner decides (the store's chain becomes the document's chain). To move a draft to
/// another chain the owner first clears its store and corrects the printed merchant name.
/// </summary>
internal static class StoreChainRule
{
    public const string MismatchCode = "store_chain_mismatch";

    /// <summary>The chains the document is known to belong to (0, 1 or, when store and printed name disagree, 2).</summary>
    public static async Task<Guid[]> KnownChainsAsync(BasketDbContext db, Guid? currentStoreId, string? printedMerchantName, CancellationToken ct)
    {
        var known = new List<Guid>();
        if (currentStoreId is { } store &&
            await db.Stores.AsNoTracking().Where(row => row.Id == store).Select(row => (Guid?)row.ChainId).SingleOrDefaultAsync(ct) is { } chain)
            known.Add(chain);
        if (RetailerNormalizer.NameKey(printedMerchantName) is { } key &&
            await ChainLookup.FindAsync(db, key, null, verifiedOnly: true, ct) is [var printed])
            known.Add(printed);
        return known.Distinct().ToArray();
    }

    /// <summary>True when the document is known to belong to a chain other than <paramref name="storeChainId"/>.</summary>
    public static async Task<bool> MismatchAsync(BasketDbContext db, Guid storeChainId, Guid? currentStoreId, string? printedMerchantName,
        CancellationToken ct)
        => (await KnownChainsAsync(db, currentStoreId, printedMerchantName, ct)).Any(chain => chain != storeChainId);
}

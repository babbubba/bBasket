using Microsoft.EntityFrameworkCore;

namespace bBasket.Infrastructure.Persistence;

/// <summary>
/// The one definition of a usable store: the store is Verified and so is its chain. A store of a suspended or deprecated chain is
/// treated as not verified everywhere: it is not searchable or readable, cannot be attached to a draft or relinked to a published
/// receipt, does not group spending as a verified store, and does not make a price identity verified. The price projection checks
/// the same predicate under its row locks in SQL (<c>s.is_verified AND c.status = 'Verified'</c>).
/// </summary>
public static class VerifiedStoreQuery
{
    /// <summary>Stores whose record and chain are both Verified (no tracking).</summary>
    public static IQueryable<Store> VerifiedStores(this BasketDbContext db)
        => db.Stores.AsNoTracking().Where(store => store.Status == CatalogStatus.Verified &&
            db.RetailChains.Any(chain => chain.Id == store.ChainId && chain.Status == CatalogStatus.Verified));
}

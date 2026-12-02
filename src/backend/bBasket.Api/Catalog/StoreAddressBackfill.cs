using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

/// <summary>
/// Recomputes <c>normalized_address</c> of the stores written with another (or no) address normalizer version. Idempotent: a store
/// whose version is current is not touched. Run by the <c>--migrate</c> command right after the migrations (the key cannot be
/// computed in SQL), so existing exact lookups keep working after a normalizer change.
/// </summary>
internal static class StoreAddressBackfill
{
    public static async Task<int> RunAsync(BasketDbContext db, CancellationToken ct)
    {
        var total = 0;
        while (true)
        {
            var batch = await db.Stores.Where(row => row.AddressNormalizerVersion != AddressNormalizer.Version || row.AddressNormalizerVersion == null)
                .OrderBy(row => row.Id).Take(500).ToArrayAsync(ct);
            if (batch.Length == 0) return total;
            foreach (var store in batch)
            {
                store.NormalizedAddress = AddressNormalizer.Normalize(store.Address);
                // A store without an address keeps a null key; the version is still recorded so it is not visited again.
                store.AddressNormalizerVersion = AddressNormalizer.Version;
            }
            await db.SaveChangesAsync(ct);
            total += batch.Length;
            db.ChangeTracker.Clear();
        }
    }
}

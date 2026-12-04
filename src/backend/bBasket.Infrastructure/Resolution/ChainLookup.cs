using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Infrastructure.Resolution;

/// <summary>
/// Exact chain lookup by normalized name (<see cref="RetailChain.NormalizedName"/>, indexed) or normalized banner alias; shared by the
/// resolver and the retailer approval (one definition of "same chain"). Equality only.
/// </summary>
public static class ChainLookup
{
    /// <summary>Chains (optionally of one country) answering to <paramref name="key"/>, by name or alias; resolution reads only Verified ones.</summary>
    public static async Task<Guid[]> FindAsync(BasketDbContext db, string key, string? country, bool verifiedOnly, CancellationToken ct)
    {
        var (byName, byAlias) = await FindByKindAsync(db, key, country, verifiedOnly, ct);
        return byName.Concat(byAlias).Distinct().Order().ToArray();
    }

    /// <summary>The chains whose normalized canonical name equals the key, and (separately) those that only have it as an alias.</summary>
    public static async Task<(Guid[] ByName, Guid[] ByAlias)> FindByKindAsync(BasketDbContext db, string key, string? country, bool verifiedOnly,
        CancellationToken ct)
    {
        var scoped = db.RetailChains.AsNoTracking().Where(row => (country == null || row.Country == country) &&
            (!verifiedOnly || row.Status == CatalogStatus.Verified));
        var byName = await scoped.Where(row => row.NormalizedName == key).OrderBy(row => row.Id).Select(row => row.Id).Take(5).ToArrayAsync(ct);
        var byAlias = await scoped.Where(row => row.Aliases.Contains(key) && row.NormalizedName != key).OrderBy(row => row.Id)
            .Select(row => row.Id).Take(5).ToArrayAsync(ct);
        return (byName, byAlias);
    }
}

using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Infrastructure.Aliases;

/// <summary>
/// Product merges: a merged (Deprecated) product carries <c>redirect_id</c> to its survivor. Lookups follow the chain to the
/// terminal record; a format of the merged product maps to the survivor's Verified format with the same pack when that is
/// unique, otherwise it is dropped (and the caller flags the line for review). Published history is never rewritten.
/// </summary>
public sealed class CatalogRedirects
{
    private const int MaxChain = 16;
    private readonly Dictionary<Guid, Guid> redirects;
    private readonly Dictionary<Guid, Guid?> formats;

    private CatalogRedirects(Dictionary<Guid, Guid> redirects, Dictionary<Guid, Guid?> formats)
    {
        this.redirects = redirects;
        this.formats = formats;
    }

    public static CatalogRedirects None { get; } = new([], []);

    public bool Any => redirects.Count > 0;

    public static async Task<CatalogRedirects> LoadAsync(BasketDbContext db, CancellationToken ct)
    {
        var direct = await db.CommercialProducts.AsNoTracking()
            .Where(row => row.RedirectId != null && row.Status == CatalogStatus.Deprecated)
            .Select(row => new { row.Id, Target = row.RedirectId!.Value }).ToDictionaryAsync(row => row.Id, row => row.Target, ct);
        if (direct.Count == 0) return None;

        var terminal = direct.Keys.ToDictionary(id => id, id => Follow(direct, id));
        var involved = terminal.Keys.Concat(terminal.Values).Distinct().ToArray();
        var packs = await db.ProductFormats.AsNoTracking().Where(row => involved.Contains(row.ProductId))
            .Select(row => new
            {
                row.Id, row.ProductId, row.Status, row.ValidTo,
                Pack = new PackShape(row.NetQuantity, row.NetUnit, row.DrainedQuantity, row.DrainedUnit, row.PackCount, row.QuantityPerPiece)
            }).ToArrayAsync(ct);
        var map = new Dictionary<Guid, Guid?>();
        foreach (var (merged, survivor) in terminal)
        {
            var survivors = packs.Where(row => row.ProductId == survivor && row.Status == CatalogStatus.Verified).ToArray();
            foreach (var format in packs.Where(row => row.ProductId == merged))
            {
                var same = survivors.Where(row => row.Pack == format.Pack).ToArray();
                map[format.Id] = same.Length == 1 ? same[0].Id : null;
            }
        }
        return new CatalogRedirects(terminal, map);
    }

    /// <summary>The terminal product of a (possibly merged) product.</summary>
    public Guid Terminal(Guid productId) => redirects.GetValueOrDefault(productId, productId);

    public bool IsMerged(Guid productId) => redirects.ContainsKey(productId);

    /// <summary>The survivor's equivalent format for a format of a merged product (null when there is none).</summary>
    public Guid? MapFormat(Guid productId, Guid? formatId)
        => formatId is null || !redirects.ContainsKey(productId) ? formatId : formats.GetValueOrDefault(formatId.Value);

    private static Guid Follow(Dictionary<Guid, Guid> direct, Guid id)
    {
        for (var step = 0; step < MaxChain && direct.TryGetValue(id, out var next) && next != id; step++) id = next;
        return id;
    }
}

using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

/// <summary>
/// A format that supersedes another (400 g to 380 g) closes the validity of the Verified aliases that pointed to the old
/// format at the new <c>validFrom</c>; each gets a product-only successor from that date (marked
/// <c>FormatChangedFrom</c>) so the product still matches while the resolver reports <c>FormatChanged</c> and no format.
/// The same applies to the active private overrides of the proposing workspace. Earlier dates keep resolving to the old
/// format, and published receipts are never touched.
/// </summary>
internal static class FormatSupersession
{
    /// <param name="save">Saves pending changes (and audits them); called between the closing and the successors so the validity exclusion constraints never see an overlap.</param>
    public static async Task ApplyAsync(BasketDbContext db, Guid productId, Guid oldFormatId, DateOnly from, Guid? workspaceId,
        Func<CancellationToken, Task> save, CancellationToken ct)
    {
        await save(ct);
        var aliases = await db.GlobalReceiptAliases.Where(row => row.ProductId == productId && row.FormatId == oldFormatId &&
            row.Status == CatalogStatus.Verified && row.ValidFrom < from && (row.ValidTo == null || row.ValidTo > from)).ToListAsync(ct);
        var overrides = workspaceId is { } workspace
            ? await db.PrivateAliasOverrides.IgnoreQueryFilters().Where(row => row.WorkspaceId == workspace && row.ProductId == productId &&
                row.FormatId == oldFormatId && row.Status == PrivateAliasStatus.Active && row.ValidFrom < from &&
                (row.ValidTo == null || row.ValidTo > from)).ToListAsync(ct)
            : [];
        if (aliases.Count == 0 && overrides.Count == 0) return;

        var aliasEnds = aliases.ToDictionary(row => row.Id, row => row.ValidTo);
        var overrideEnds = overrides.ToDictionary(row => row.Id, row => row.ValidTo);
        foreach (var alias in aliases)
        {
            alias.ValidTo = from;
            alias.Version++;
        }
        foreach (var row in overrides) row.ValidTo = from;
        await save(ct);

        foreach (var alias in aliases)
        {
            db.GlobalReceiptAliases.Add(new GlobalReceiptAlias
            {
                Id = Guid.NewGuid(), ChainId = alias.ChainId, StoreId = alias.StoreId, PrintedCode = alias.PrintedCode,
                RawExample = alias.RawExample, NormalizedText = alias.NormalizedText, NormalizerVersion = alias.NormalizerVersion,
                ProductId = alias.ProductId, FormatId = null, FormatChangedFrom = oldFormatId, Status = CatalogStatus.Verified,
                ValidFrom = from, ValidTo = aliasEnds[alias.Id]
            });
        }
        foreach (var row in overrides)
        {
            db.PrivateAliasOverrides.Add(new PrivateAliasOverride
            {
                Id = Guid.NewGuid(), WorkspaceId = row.WorkspaceId, ChainId = row.ChainId, StoreId = row.StoreId,
                PrintedCode = row.PrintedCode, NormalizedText = row.NormalizedText, NormalizerVersion = row.NormalizerVersion,
                ProductId = row.ProductId, FormatId = null, FormatChangedFrom = oldFormatId, Status = PrivateAliasStatus.Active,
                ValidFrom = from, ValidTo = overrideEnds[row.Id], CreatedAt = DateTimeOffset.UtcNow
            });
        }
    }
}

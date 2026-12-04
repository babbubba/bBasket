using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

/// <summary>
/// Computes the printed merchant key and its opaque handle of the receipt revisions published before they existed, or with a superseded
/// key version, right after the migrations (<c>--migrate</c>, every deploy path). The key cannot be computed in SQL. Only key, version
/// and handle change, together (the revision content is never touched, and the database refuses a version that does not increase);
/// rows already at the current version are not visited, so a second run changes nothing. Runs across workspaces with set-based
/// updates (no change tracker, no workspace scope), in batches ordered by id.
/// </summary>
public static class PrintedMerchantKeyBackfill
{
    private const int BatchSize = 500;

    /// <summary>Returns how many revisions got a key of the current version.</summary>
    public static async Task<int> RunAsync(BasketDbContext db, CancellationToken ct)
    {
        var version = PrintedMerchantKey.Version;
        var superseded = PrintedMerchantKey.SupersededVersions;
        var total = 0;
        while (true)
        {
            var batch = await db.ReceiptRevisions.IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.PrintedMerchantKeyVersion == null || superseded.Contains(row.PrintedMerchantKeyVersion))
                .OrderBy(row => row.Id).Take(BatchSize)
                .Select(row => new { row.Id, row.WorkspaceId, row.MerchantName, row.MerchantAddress }).ToArrayAsync(ct);
            if (batch.Length == 0) return total;
            var ids = batch.Select(row => row.Id).ToArray();
            var keys = batch.Select(row => PrintedMerchantKey.Of(row.MerchantName, row.MerchantAddress)).ToArray();
            var handles = batch.Select((row, index) => PrintedMerchantKey.Handle(row.WorkspaceId, keys[index])).ToArray();
            total += await db.Database.ExecuteSqlAsync($"""
                UPDATE personal.receipt_revisions AS r
                SET printed_merchant_key = u.key, printed_merchant_handle = u.handle, printed_merchant_key_version = {version}
                FROM unnest({ids}, {keys}, {handles}) AS u(id, key, handle)
                WHERE r.id = u.id
                """, ct);
        }
    }
}

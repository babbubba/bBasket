using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

/// <summary>
/// Computes the printed merchant key of the receipt revisions published before it existed, or with an older key version, right after
/// the migrations (<c>--migrate</c>, every deploy path). The key cannot be computed in SQL. Only the key and its version change (the
/// revision content is never touched); rows already at the current version are not visited, so a second run changes nothing.
/// Runs across workspaces with set-based updates (no change tracker, no workspace scope), in batches ordered by id.
/// </summary>
public static class PrintedMerchantKeyBackfill
{
    private const int BatchSize = 500;

    /// <summary>Returns how many revisions got a key of the current version.</summary>
    public static async Task<int> RunAsync(BasketDbContext db, CancellationToken ct)
    {
        var version = PrintedMerchantKey.Version;
        var total = 0;
        while (true)
        {
            var batch = await db.ReceiptRevisions.IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.PrintedMerchantKeyVersion == null || row.PrintedMerchantKeyVersion != version)
                .OrderBy(row => row.Id).Take(BatchSize)
                .Select(row => new { row.Id, row.MerchantName, row.MerchantAddress }).ToArrayAsync(ct);
            if (batch.Length == 0) return total;
            var ids = batch.Select(row => row.Id).ToArray();
            var keys = batch.Select(row => PrintedMerchantKey.Of(row.MerchantName, row.MerchantAddress)).ToArray();
            total += await db.Database.ExecuteSqlAsync($"""
                UPDATE personal.receipt_revisions AS r SET printed_merchant_key = u.key, printed_merchant_key_version = {version}
                FROM unnest({ids}, {keys}) AS u(id, key)
                WHERE r.id = u.id
                """, ct);
        }
    }
}

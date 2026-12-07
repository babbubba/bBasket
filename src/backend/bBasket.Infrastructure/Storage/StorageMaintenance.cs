using bBasket.Infrastructure.Diagnostics;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Infrastructure.Storage;

public sealed class StorageMaintenance(BasketDbContext db, IObjectStorage storage, TimeProvider time,
    ExtractionDiagnosticsPurger? diagnosticsPurger = null)
{
    public async Task<SweepResult> SweepAsync(CancellationToken cancellationToken = default)
    {
        // Expired diagnostics artifacts (ADR-36) are purged here too, so the TTL holds even when Processing:Enabled is off and the
        // Quartz purge job is not scheduled. Done first: the sweep below then never sees their objects.
        var purged = diagnosticsPurger is null ? 0 : await diagnosticsPurger.PurgeAsync(cancellationToken);
        var now = time.GetUtcNow();
        var candidates = storage.ListOrphanCandidates(now.AddHours(-48)).ToArray();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({ReceiptUploadService.GarbageCollectionLock})",
            cancellationToken);

        // This maintenance command is offline and intentionally visits all workspace partitions.
        var uploads = db.ReceiptUploads.IgnoreQueryFilters();
        var pages = db.ReceiptUploadPages.IgnoreQueryFilters();
        var images = db.ReceiptImages.IgnoreQueryFilters();
        var nutritionImages = db.NutritionImages.IgnoreQueryFilters();
        var diagnostics = db.ExtractionDiagnosticArtifacts.IgnoreQueryFilters();
        var geometries = db.ReceiptPageGeometries.IgnoreQueryFilters();
        var expired = uploads.Where(upload => upload.Status == ReceiptUploadStatus.Open && upload.ExpiresAt <= now);
        await pages.Where(page => expired.Any(upload => upload.WorkspaceId == page.WorkspaceId && upload.Id == page.UploadId))
            .ExecuteDeleteAsync(cancellationToken);
        var stages = await expired.ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, ReceiptUploadStatus.Expired)
            .SetProperty(row => row.Version, row => row.Version + 1), cancellationToken);
        await uploads.Where(row => row.Status != ReceiptUploadStatus.Open && row.ExpiresAt < now.AddDays(-7))
            .ExecuteDeleteAsync(cancellationToken);
        await db.ReceiptOperations.IgnoreQueryFilters().Where(row => row.ExpiresAt <= now)
            .ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        // File deletion can only follow durable metadata changes. Recheck references under a new lock.
        await using var sweep = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({ReceiptUploadService.GarbageCollectionLock})",
            cancellationToken);
        var removed = 0;
        foreach (var candidate in candidates)
        {
            var workspaceId = candidate.WorkspaceId;
            var key = candidate.Key;
            if (!candidate.Temporary && (await pages.AnyAsync(page => page.WorkspaceId == workspaceId &&
                    (page.Data.OriginalKey == key || page.Data.DerivedKey == key), cancellationToken) ||
                await images.AnyAsync(image => image.WorkspaceId == workspaceId &&
                    (image.Data.OriginalKey == key || image.Data.DerivedKey == key), cancellationToken) ||
                await nutritionImages.AnyAsync(image => image.WorkspaceId == workspaceId &&
                    (image.Data.OriginalKey == key || image.Data.DerivedKey == key), cancellationToken) ||
                // Normalized derivatives (G4, ADR-37) live as long as their page geometry: never swept while referenced.
                await geometries.AnyAsync(row => row.WorkspaceId == workspaceId && row.NormalizedKey == key, cancellationToken) ||
                // Diagnostic artifacts (ADR-36) have their own, shorter retention: only the diagnostics purge removes them.
                await diagnostics.AnyAsync(row => row.WorkspaceId == workspaceId && row.ObjectKey == key, cancellationToken)))
            {
                continue;
            }

            storage.Delete(candidate);
            removed++;
        }

        await sweep.CommitAsync(cancellationToken);
        return new SweepResult(stages, removed, purged);
    }
}

public sealed record SweepResult(int ExpiredStages, int RemovedObjects, int PurgedDiagnostics = 0);

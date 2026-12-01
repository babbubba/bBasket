using System.Security.Cryptography;
using System.Text;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Infrastructure.Storage;

public sealed class ReceiptUploadService(BasketDbContext db, IObjectStorage storage, TimeProvider time)
{
    internal const long GarbageCollectionLock = 0x624261736B657409;
    private static readonly SemaphoreSlim DecodeSlots = new(2);

    public async Task<ReceiptUpload> CreateAsync(Guid workspaceId, Guid actorId, string? securityStamp,
        string idempotencyKey, UploadTarget target, CancellationToken cancellationToken)
    {
        var keyHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(idempotencyKey)));
        var lockKey = $"{workspaceId:N}:{actorId:N}:{keyHash}";
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 9))", cancellationToken);
        await RequireActiveWriterAsync(workspaceId, actorId, securityStamp, cancellationToken);
        var prior = await db.ReceiptUploads.SingleOrDefaultAsync(row => row.WorkspaceId == workspaceId &&
            row.ActorId == actorId && row.IdempotencyKeyHash == keyHash, cancellationToken);
        if (prior is not null)
        {
            if (target != new UploadTarget(prior.ReceiptId, prior.DraftId, prior.ExpectedDraftVersion))
            {
                throw new ReceiptStorageException(409, "idempotency_conflict");
            }
            return prior;
        }

        if (target.DraftId.HasValue)
        {
            var version = await db.ReceiptDrafts.Where(row => row.WorkspaceId == workspaceId &&
                    row.Id == target.DraftId && row.ReceiptId == target.ReceiptId)
                .Select(row => (long?)row.Version).SingleOrDefaultAsync(cancellationToken);
            if (!version.HasValue) throw new ReceiptStorageException(404, "not_found");
            if (version != target.ExpectedDraftVersion) throw new ReceiptStorageException(412, "draft_version_mismatch");
        }

        var now = time.GetUtcNow();
        now = now.AddTicks(-(now.Ticks % 10)); // Preserve PostgreSQL's timestamp precision on an idempotent replay.
        var upload = new ReceiptUpload
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, ActorId = actorId, IdempotencyKeyHash = keyHash,
            ReceiptId = target.ReceiptId, DraftId = target.DraftId, ExpectedDraftVersion = target.ExpectedDraftVersion,
            CreatedAt = now, ExpiresAt = now.AddHours(24)
        };
        db.ReceiptUploads.Add(upload);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return upload;
    }

    public async Task<ReceiptUpload> GetAsync(Guid id, Guid actorId, CancellationToken cancellationToken)
        => await db.ReceiptUploads.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id && row.ActorId == actorId,
               cancellationToken) ?? throw new ReceiptStorageException(404, "not_found");

    public Task<ReceiptUploadPage[]> PagesAsync(Guid id, CancellationToken cancellationToken)
        => db.ReceiptUploadPages.AsNoTracking().Where(row => row.UploadId == id).OrderBy(row => row.PageIndex)
            .ToArrayAsync(cancellationToken);

    public async Task<PendingReceiptPage> PreparePageAsync(Guid workspaceId, Stream content, string? mediaType,
        CancellationToken cancellationToken)
    {
        var original = await storage.StageAsync(workspaceId, content, ReceiptImageLimits.MaxImageBytes, cancellationToken);
        try
        {
            await DecodeSlots.WaitAsync(cancellationToken);
            ReceiptImageDecoder.DecodedImage decoded;
            try
            {
                using var input = original.OpenRead();
                decoded = ReceiptImageDecoder.Decode(input, mediaType);
            }
            finally { DecodeSlots.Release(); }

            using var encoded = new MemoryStream(decoded.Bytes, writable: false);
            var derived = await storage.StageAsync(workspaceId, encoded, ReceiptImageLimits.MaxImageBytes, cancellationToken);
            return new PendingReceiptPage(original, derived, new ReceiptImageData(original.Key, derived.Key, original.Sha256,
                derived.Sha256, decoded.Mime, original.Bytes, decoded.Width, decoded.Height, decoded.Origin,
                decoded.DerivedWidth, decoded.DerivedHeight));
        }
        catch
        {
            original.Dispose();
            throw;
        }
    }

    public async Task<long> PutPageAsync(Guid workspaceId, Guid actorId, string? securityStamp, Guid id, int pageIndex,
        long expectedVersion, PendingReceiptPage pending, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await RequireActiveWriterAsync(workspaceId, actorId, securityStamp, cancellationToken);
        var upload = await LockOpenUploadAsync(workspaceId, actorId, id, cancellationToken);
        var pages = await db.ReceiptUploadPages.Where(row => row.UploadId == id).ToArrayAsync(cancellationToken);
        var previous = pages.FirstOrDefault(row => row.PageIndex == pageIndex);
        if (previous?.Data.Sha256 == pending.Data.Sha256)
        {
            return upload.Version;
        }

        RequireVersion(upload, expectedVersion);
        CheckTotals(pages.Where(row => row.PageIndex != pageIndex).Select(row => row.Data).Append(pending.Data));
        if (previous is not null)
        {
            previous.Data = pending.Data;
        }
        else
        {
            db.ReceiptUploadPages.Add(new ReceiptUploadPage
                { WorkspaceId = workspaceId, UploadId = id, PageIndex = pageIndex, Data = pending.Data });
        }

        pending.Promote();
        upload.Version++;
        upload.ExpiresAt = time.GetUtcNow().AddHours(24);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return upload.Version;
    }

    public async Task CancelAsync(Guid workspaceId, Guid actorId, string? securityStamp, Guid id,
        long expectedVersion, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await RequireActiveWriterAsync(workspaceId, actorId, securityStamp, cancellationToken);
        var upload = await LockOpenUploadAsync(workspaceId, actorId, id, cancellationToken);
        RequireVersion(upload, expectedVersion);
        await db.ReceiptUploadPages.Where(row => row.UploadId == id).ExecuteDeleteAsync(cancellationToken);
        upload.Status = ReceiptUploadStatus.Cancelled;
        upload.ExpiresAt = time.GetUtcNow();
        upload.Version++;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<ReceiptUpload> LockOpenUploadAsync(Guid workspaceId, Guid actorId, Guid id,
        CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("An upload transaction is required.");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared({GarbageCollectionLock})", cancellationToken);
        var upload = await db.ReceiptUploads.FromSqlInterpolated($"""
                SELECT * FROM personal.receipt_uploads WHERE workspace_id = {workspaceId} AND id = {id}
                AND actor_id = {actorId} FOR UPDATE
                """).SingleOrDefaultAsync(cancellationToken) ?? throw new ReceiptStorageException(404, "not_found");
        RequireOpen(upload);
        return upload;
    }

    public void RequireOpen(ReceiptUpload upload)
    {
        if (upload.Status == ReceiptUploadStatus.Expired ||
            (upload.Status == ReceiptUploadStatus.Open && upload.ExpiresAt <= time.GetUtcNow()))
        {
            throw new ReceiptStorageException(410, "upload_expired");
        }
        if (upload.Status != ReceiptUploadStatus.Open) throw new ReceiptStorageException(409, "upload_closed");
    }

    /// <summary>Promotes references in the caller's receipt/draft/job transaction. The files are already immutable.</summary>
    public async Task AttachAsync(ReceiptUpload locked, ReceiptDraft draft, long expectedVersion,
        IReadOnlyList<string> pageHashes, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null || locked.WorkspaceId != draft.WorkspaceId ||
            (locked.DraftId.HasValue && (locked.DraftId != draft.Id || locked.ReceiptId != draft.ReceiptId ||
                                        locked.ExpectedDraftVersion != draft.Version)))
        {
            throw new ReceiptStorageException(409, "upload_target_conflict");
        }
        RequireOpen(locked);
        RequireVersion(locked, expectedVersion);
        var pages = await db.ReceiptUploadPages.Where(row => row.UploadId == locked.Id).OrderBy(row => row.PageIndex)
            .ToArrayAsync(cancellationToken);
        if (pages.Length == 0 || pages.Length != pageHashes.Count ||
            pages.Where((page, index) => page.PageIndex != index || page.Data.Sha256 != pageHashes[index]).Any())
        {
            throw new ReceiptStorageException(422, "upload_page_manifest_mismatch");
        }
        await AppendImagesAsync(draft, pages.Select(page => page.Data).ToArray(), deduplicate: false, cancellationToken);
        db.ReceiptUploadPages.RemoveRange(pages);
        locked.Status = ReceiptUploadStatus.Attached;
        locked.ExpiresAt = time.GetUtcNow();
        locked.Version++;
    }

    /// <summary>
    /// Attaches the prepared label photos of a nutrition capture (the originals are private to the workspace, like receipt
    /// pages). Runs in the caller's capture transaction under the shared storage lock, then promotes the staged files.
    /// </summary>
    public async Task AttachNutritionImagesAsync(Guid workspaceId, Guid captureId, IReadOnlyList<PendingReceiptPage> pages,
        CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("A capture transaction is required.");
        if (pages.Count is < 1 or > 3) throw new ReceiptStorageException(422, "nutrition_image_count");
        CheckTotals(pages.Select(page => page.Data));
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock_shared({GarbageCollectionLock})", cancellationToken);
        var now = time.GetUtcNow();
        for (var index = 0; index < pages.Count; index++)
        {
            db.NutritionImages.Add(new NutritionImage
            {
                Id = Guid.NewGuid(), WorkspaceId = workspaceId, CaptureId = captureId, PageIndex = index, Data = pages[index].Data,
                CreatedAt = now
            });
        }
        foreach (var page in pages) page.Promote();
    }

    /// <summary>Copies unique page references while keeping the source draft and its originals intact.</summary>
    public async Task<int> MergePagesAsync(ReceiptDraft source, ReceiptDraft target, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null || source.WorkspaceId != target.WorkspaceId || source.Id == target.Id)
        {
            throw new ReceiptStorageException(409, "upload_target_conflict");
        }

        var images = await db.ReceiptImages.Where(row => row.DraftId == source.Id).OrderBy(row => row.PageIndex)
            .Select(row => row.Data).ToArrayAsync(cancellationToken);
        if (images.Length == 0) throw new ReceiptStorageException(422, "merge_requires_pages");
        return await AppendImagesAsync(target, images, deduplicate: true, cancellationToken);
    }

    private async Task<int> AppendImagesAsync(ReceiptDraft draft, ReceiptImageData[] images, bool deduplicate,
        CancellationToken cancellationToken)
    {
        var existing = await db.ReceiptImages.Where(row => row.DraftId == draft.Id).OrderBy(row => row.PageIndex)
            .Select(row => new { row.PageIndex, row.Data }).ToArrayAsync(cancellationToken);
        if (deduplicate)
        {
            var hashes = existing.Select(row => row.Data.Sha256).ToHashSet(StringComparer.Ordinal);
            images = images.Where(image => hashes.Add(image.Sha256)).ToArray();
        }
        CheckTotals(existing.Select(row => row.Data).Concat(images));
        var nextPage = existing.Length == 0 ? 0 : existing[^1].PageIndex + 1;
        foreach (var image in images)
        {
            db.ReceiptImages.Add(new ReceiptImage
            {
                Id = Guid.NewGuid(), WorkspaceId = draft.WorkspaceId, ReceiptId = draft.ReceiptId, DraftId = draft.Id,
                PageIndex = nextPage++, Data = image
            });
        }
        return images.Length;
    }

    private async Task RequireActiveWriterAsync(Guid workspaceId, Guid actorId, string? securityStamp, CancellationToken cancellationToken)
    {
        var active = await WorkspaceWriteGuard.IsActiveAsync(db, workspaceId, actorId, securityStamp, cancellationToken);
        if (!active) throw new ReceiptStorageException(403, "forbidden");
    }

    private static void RequireVersion(ReceiptUpload upload, long expected)
    {
        if (upload.Version != expected) throw new ReceiptStorageException(412, "upload_version_mismatch");
    }

    private static void CheckTotals(IEnumerable<ReceiptImageData> source)
    {
        var images = source.ToArray();
        if (images.Length > ReceiptImageLimits.MaxPages || images.Sum(image => image.Bytes) > ReceiptImageLimits.MaxUploadBytes ||
            images.Sum(image => (long)image.Width * image.Height) > ReceiptImageLimits.MaxUploadPixels)
        {
            throw new ReceiptStorageException(413, "upload_total_limit");
        }
    }
}

public sealed record UploadTarget(Guid? ReceiptId = null, Guid? DraftId = null, long? ExpectedDraftVersion = null);

public sealed class PendingReceiptPage(IPendingObject original, IPendingObject derived, ReceiptImageData data) : IDisposable
{
    public ReceiptImageData Data => data;
    internal void Promote() { original.Promote(); derived.Promote(); }
    public void Dispose() { original.Dispose(); derived.Dispose(); }
}

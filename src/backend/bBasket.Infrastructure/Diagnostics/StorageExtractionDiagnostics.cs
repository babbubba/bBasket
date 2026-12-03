using System.Text.Json;
using System.Text.Json.Serialization;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace bBasket.Infrastructure.Diagnostics;

/// <summary>
/// Enabled implementation of <see cref="IExtractionDiagnostics"/> (ADR-36 section 6): one JSON artifact per call in the owning workspace's
/// private object storage plus an index row with ids, hash, size and expiry. No application encryption (decision D6): same protection
/// as the receipt originals, short retention. Best effort: any failure is logged with ids and sizes only and never reaches the job.
/// </summary>
public sealed class StorageExtractionDiagnostics(IServiceScopeFactory scopes, ExtractionDiagnosticsOptions options,
    TimeProvider clock, ILogger<StorageExtractionDiagnostics> logger) : IExtractionDiagnostics
{
    public const string Schema = "extraction-diagnostics-v1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() }
    };

    public bool Enabled => options.Enabled;

    public async ValueTask CaptureAsync(ExtractionDiagnosticScope scope, string stage, object content, CancellationToken ct)
    {
        if (!options.Enabled) return;
        try
        {
            var now = clock.GetUtcNow();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schema = Schema, stage, jobId = scope.JobId, attempt = scope.Attempt, pageIndex = scope.PageIndex,
                segmentIndex = scope.SegmentIndex, tileIndex = scope.TileIndex, createdAt = now, content
            }, Json);
            if (bytes.LongLength > options.MaxBytesPerArtifact)
            {
                logger.LogWarning("Diagnostics artifact {Stage} of job {JobId} skipped: {Bytes} bytes exceed the artifact limit.",
                    stage, scope.JobId, bytes.LongLength);
                return;
            }

            await using var serviceScope = scopes.CreateAsyncScope();
            var provider = serviceScope.ServiceProvider;
            provider.GetRequiredService<WorkspaceScope>().Bind(scope.WorkspaceId);
            var db = provider.GetRequiredService<BasketDbContext>();
            var storage = provider.GetRequiredService<IObjectStorage>();

            var receiptId = await db.ProcessingJobs.AsNoTracking().Where(job => job.Id == scope.JobId)
                .Select(job => (Guid?)job.ReceiptId).SingleOrDefaultAsync(ct);
            if (receiptId is null) return;
            var used = await db.ExtractionDiagnosticArtifacts.Where(row => row.JobId == scope.JobId)
                .SumAsync(row => (long?)row.Bytes, ct) ?? 0;
            if (used + bytes.LongLength > options.MaxBytesPerJob)
            {
                logger.LogWarning("Diagnostics artifact {Stage} of job {JobId} skipped: the job budget of {Budget} bytes is spent.",
                    stage, scope.JobId, options.MaxBytesPerJob);
                return;
            }

            using var pending = await storage.StageAsync(scope.WorkspaceId, new MemoryStream(bytes, writable: false),
                options.MaxBytesPerArtifact, ct);
            pending.Promote();
            try
            {
                db.ExtractionDiagnosticArtifacts.Add(new ExtractionDiagnosticArtifact
                {
                    Id = Guid.NewGuid(), WorkspaceId = scope.WorkspaceId, ReceiptId = receiptId.Value, JobId = scope.JobId,
                    DraftId = scope.DraftId, Attempt = scope.Attempt, PageIndex = scope.PageIndex, SegmentIndex = scope.SegmentIndex,
                    TileIndex = scope.TileIndex, Stage = stage, ObjectKey = pending.Key, Sha256 = pending.Sha256,
                    Bytes = pending.Bytes, CreatedAt = now, ExpiresAt = now + options.Retention
                });
                await db.SaveChangesAsync(ct);
            }
            catch
            {
                try { storage.Delete(new StoredObject(scope.WorkspaceId, pending.Key, Temporary: false)); } catch { /* swept later */ }
                throw;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Never content: stage, ids and the exception type only.
            logger.LogWarning("Diagnostics capture of {Stage} for job {JobId} failed ({Type}).", stage, scope.JobId,
                exception.GetType().Name);
        }
    }
}

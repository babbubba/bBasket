using bBasket.Api.Security;
using bBasket.Infrastructure.Diagnostics;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

/// <summary>
/// Read access to the structured extraction diagnostics (ADR-36, decisions D5 and D7): API only, no UI. Only a principal that
/// holds AiConfigurationAdmin AND belongs to the workspace that owns the receipt (the queries are workspace-scoped, so another
/// workspace's job is simply not found). The feature is disabled by deploy configuration by default: then and after expiry the
/// answer is 404. Every read is audited (actor, job, artifact) before any content leaves; the audit never holds content.
/// The routes are deliberately kept out of api-v1.json and the generated client (D7, runbook operations.md).
/// </summary>
internal static class ExtractionDiagnosticsEndpoints
{
    public static void MapExtractionDiagnostics(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/receipts/{receiptId:guid}/jobs/{jobId:guid}/diagnostics")
            .RequireAuthorization(BasketPolicies.AiConfigurationAdmin, BasketPolicies.Workspace).WithTags("Extraction diagnostics")
            .ExcludeFromDescription();
        group.MapGet("", ListAsync).WithName("ListExtractionDiagnostics").Produces<DiagnosticArtifactView[]>().ProducesProblem(404)
            .WithSummary("List the stored diagnostic artifacts of an extraction job (admin and workspace member; audited).");
        group.MapGet("/{artifactId:guid}", ReadAsync).WithName("ReadExtractionDiagnostic").ProducesProblem(404)
            .WithSummary("Read one diagnostic artifact (JSON, private content; audited).");
    }

    private static async Task<IResult> ListAsync(Guid receiptId, Guid jobId, RequestActor actor, BasketDbContext db,
        ExtractionDiagnosticsOptions options, TimeProvider clock, ILogger<ExtractionDiagnosticsLog> logger, CancellationToken ct)
    {
        if (!options.Enabled || !await JobExistsAsync(db, receiptId, jobId, ct)) return TypedResults.NotFound();
        var now = clock.GetUtcNow();
        var rows = await db.ExtractionDiagnosticArtifacts.AsNoTracking()
            .Where(row => row.JobId == jobId && row.ReceiptId == receiptId && row.ExpiresAt > now)
            .OrderBy(row => row.CreatedAt).ThenBy(row => row.Id)
            .Select(row => new DiagnosticArtifactView(row.Id, row.Stage, row.Attempt, row.PageIndex, row.SegmentIndex, row.TileIndex,
                row.Bytes, row.Sha256, row.CreatedAt, row.ExpiresAt)).ToArrayAsync(ct);
        if (rows.Length == 0) return TypedResults.NotFound();
        await AuditAsync(db, actor, receiptId, jobId, null, "List", now, logger, ct);
        return TypedResults.Ok(rows);
    }

    private static async Task<IResult> ReadAsync(Guid receiptId, Guid jobId, Guid artifactId, RequestActor actor, BasketDbContext db,
        IObjectStorage storage, ExtractionDiagnosticsOptions options, TimeProvider clock, HttpContext http,
        ILogger<ExtractionDiagnosticsLog> logger, CancellationToken ct)
    {
        if (!options.Enabled) return TypedResults.NotFound();
        var now = clock.GetUtcNow();
        var row = await db.ExtractionDiagnosticArtifacts.AsNoTracking().Where(item => item.Id == artifactId && item.JobId == jobId &&
            item.ReceiptId == receiptId && item.ExpiresAt > now).Select(item => new { item.WorkspaceId, item.ObjectKey })
            .SingleOrDefaultAsync(ct);
        if (row is null) return TypedResults.NotFound();
        Stream file;
        try { file = storage.OpenRead(row.WorkspaceId, row.ObjectKey); }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return TypedResults.NotFound(); }
        try { await AuditAsync(db, actor, receiptId, jobId, artifactId, "Read", now, logger, ct); }
        catch { await file.DisposeAsync(); throw; }
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.CacheControl = "private, no-store";
        return TypedResults.Stream(file, "application/json");
    }

    private static Task<bool> JobExistsAsync(BasketDbContext db, Guid receiptId, Guid jobId, CancellationToken ct)
        => db.ProcessingJobs.AsNoTracking().AnyAsync(job => job.Id == jobId && job.ReceiptId == receiptId, ct);

    private static async Task AuditAsync(BasketDbContext db, RequestActor actor, Guid receiptId, Guid jobId, Guid? artifactId,
        string action, DateTimeOffset now, ILogger logger, CancellationToken ct)
    {
        db.ExtractionDiagnosticAccesses.Add(new ExtractionDiagnosticAccess
        {
            Id = Guid.NewGuid(), WorkspaceId = actor.WorkspaceId!.Value, ActorId = actor.UserId, ReceiptId = receiptId,
            JobId = jobId, ArtifactId = artifactId, Action = action, CreatedAt = now
        });
        await db.SaveChangesAsync(ct);
        // Ids only, never content.
        logger.LogInformation("Diagnostics {Action} by {ActorId} for job {JobId} artifact {ArtifactId}.", action, actor.UserId, jobId,
            artifactId);
    }
}

/// <summary>Logger category of the diagnostics endpoints.</summary>
internal sealed class ExtractionDiagnosticsLog;

internal sealed record DiagnosticArtifactView(Guid Id, string Stage, int Attempt, int PageIndex, int SegmentIndex, int? TileIndex,
    long Bytes, string Sha256, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

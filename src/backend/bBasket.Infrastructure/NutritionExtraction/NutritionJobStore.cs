using System.Text.Json;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace bBasket.Infrastructure.NutritionExtraction;

internal sealed record NutritionExecution(
    Guid JobId, Guid WorkspaceId, Guid CaptureId, long CaptureVersion, long Generation, int Attempt, int CallsUsed, int CallBudget,
    DateTimeOffset DeadlineAt, string ConfigurationVersion);

internal sealed record NutritionDispatch(
    Guid JobId, int Attempt, long Generation, ProcessingJobStatus Status, DateTimeOffset? NotBefore);

internal enum NutritionOutcome { Succeeded, Transient, Failed }

internal readonly record struct NutritionResult(NutritionOutcome Outcome, NutritionJobError? Error = null, TimeSpan? RetryAfter = null,
    NutritionExtractionMapped? Mapped = null);

/// <summary>
/// Durable state machine of nutrition jobs: every transition runs in one transaction that locks the writer's workspace
/// authorization, the capture and the job (in that order, like the owner's own edits). A result is applied to the capture's
/// draft only while the capture still has the version the job started from, so a late result after an edit, a submit or a
/// discard is rejected and the job ends as cancelled. The job never touches the catalog.
/// </summary>
public sealed class NutritionJobStore(IServiceScopeFactory scopes, TimeProvider clock)
{
    /// <summary>Invalidates the capture's active job inside the caller's capture mutation transaction (edit, submit, discard).</summary>
    public static async Task FenceCaptureAsync(BasketDbContext db, Guid captureId, DateTimeOffset now, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("The locked capture transaction is required.");
        await db.NutritionJobs.Where(row => row.CaptureId == captureId &&
                (row.Status == ProcessingJobStatus.Queued || row.Status == ProcessingJobStatus.RetryScheduled ||
                 row.Status == ProcessingJobStatus.Running))
            .ExecuteUpdateAsync(update => update
                .SetProperty(row => row.Status, ProcessingJobStatus.Cancelled)
                .SetProperty(row => row.ExecutionGeneration, row => row.ExecutionGeneration + 1)
                .SetProperty(row => row.NextAttemptAt, (DateTimeOffset?)null)
                .SetProperty(row => row.LastError, (NutritionJobError?)NutritionJobError.TargetChanged)
                .SetProperty(row => row.UpdatedAt, now), ct);
    }

    /// <summary>Adds the job to the transaction that creates the capture, pinning the AI configuration.</summary>
    public NutritionJob Add(Guid workspaceId, Guid captureId, long captureVersion, Guid actorId, string configurationVersion,
        string idempotencyKeyHash, string payloadHash, Guid jobId, BasketDbContext db)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configurationVersion);
        var now = clock.GetUtcNow();
        var job = new NutritionJob
        {
            Id = jobId, WorkspaceId = workspaceId, CaptureId = captureId, CaptureVersion = captureVersion, RequestedByUserId = actorId,
            ConfigurationVersion = configurationVersion, IdempotencyKeyHash = idempotencyKeyHash, PayloadHash = payloadHash,
            CreatedAt = now, UpdatedAt = now, NextAttemptAt = now
        };
        db.NutritionJobs.Add(job);
        return job;
    }

    internal Task<NutritionExecution?> BeginAsync(NutritionDispatch dispatch, bool recovering, CancellationToken ct)
        => WithLockedJobAsync<NutritionExecution?>(dispatch.JobId, null, (job, capture, permitted, now) =>
        {
            if (job.Attempt != dispatch.Attempt || job.DispatchGeneration != dispatch.Generation ||
                !(IsDispatchable(job.Status) && job.NextAttemptAt <= now || recovering && job.Status == ProcessingJobStatus.Running))
                return null;
            if (!ValidateExecution(job, capture, permitted, now)) return null;

            job.DeadlineAt ??= now + NutritionExtractionDefaults.Deadline;
            if (job.CallsUsed >= job.CallBudget)
            {
                Finish(job, ProcessingJobStatus.Failed, NutritionJobError.BudgetExceeded, now);
                return null;
            }

            job.Status = ProcessingJobStatus.Running;
            job.ExecutionGeneration++;
            job.NextAttemptAt = null;
            job.UpdatedAt = now;
            return new NutritionExecution(job.Id, job.WorkspaceId, job.CaptureId, job.CaptureVersion, job.ExecutionGeneration,
                job.Attempt, job.CallsUsed, job.CallBudget, job.DeadlineAt.Value, job.ConfigurationVersion);
        }, ct);

    /// <summary>Reserves one durable unit of the provider budget before any external call.</summary>
    internal Task<bool> ReserveCallAsync(NutritionExecution execution, CancellationToken ct)
        => WithLockedJobAsync(execution.JobId, execution.WorkspaceId, (job, capture, permitted, now) =>
        {
            if (!MatchesExecution(job, execution) || !ValidateExecution(job, capture, permitted, now)) return false;
            if (job.CallsUsed >= job.CallBudget)
            {
                Finish(job, ProcessingJobStatus.Failed, NutritionJobError.BudgetExceeded, now);
                return false;
            }

            job.CallsUsed++;
            job.UpdatedAt = now;
            return true;
        }, ct);

    /// <summary>
    /// Ends the execution. Success writes the extracted table to the capture's draft and the report to the job in the same
    /// commit (the capture version moves on); a transient failure schedules a bounded retry. Returns true only when this
    /// commit created a retry that Quartz should schedule.
    /// </summary>
    internal Task<bool> CompleteAsync(NutritionExecution execution, NutritionResult result, CancellationToken ct)
        => WithLockedJobAsync(execution.JobId, execution.WorkspaceId, (job, capture, permitted, now) =>
        {
            if (!MatchesExecution(job, execution) || !ValidateExecution(job, capture, permitted, now)) return false;

            if (result.Outcome == NutritionOutcome.Transient)
            {
                if (job.Attempt < 3 && job.CallsUsed < job.CallBudget)
                {
                    var wait = TimeSpan.FromSeconds(job.Attempt == 1 ? 10 : 60);
                    if (result.RetryAfter is { } providerWait && providerWait > wait) wait = providerWait;
                    if (wait < job.DeadlineAt!.Value - now)
                    {
                        job.Attempt++;
                        job.DispatchGeneration++;
                        job.Status = ProcessingJobStatus.RetryScheduled;
                        job.NextAttemptAt = now + wait;
                        job.LastError = NutritionJobError.ProviderUnavailable;
                        job.UpdatedAt = now;
                        return true;
                    }
                    Finish(job, ProcessingJobStatus.Failed, NutritionJobError.DeadlineExpired, now);
                    return false;
                }
                Finish(job, ProcessingJobStatus.Failed,
                    job.CallsUsed >= job.CallBudget ? NutritionJobError.BudgetExceeded : NutritionJobError.ProviderUnavailable, now);
                return false;
            }

            if (result.Outcome == NutritionOutcome.Succeeded && result.Mapped is { } mapped)
            {
                capture!.DraftJson = JsonSerializer.Serialize(mapped.Profile, JsonSerializerOptions.Web);
                capture.Version++;
                capture.UpdatedAt = now;
                job.ReportJson = JsonSerializer.Serialize(mapped.Report, JsonSerializerOptions.Web);
                Finish(job, ProcessingJobStatus.Succeeded, null, now);
                return false;
            }

            if (result.Mapped is { } failedWith) job.ReportJson = JsonSerializer.Serialize(failedWith.Report, JsonSerializerOptions.Web);
            Finish(job, ProcessingJobStatus.Failed, result.Error ?? NutritionJobError.InvalidOutput, now);
            return false;
        }, ct);

    internal Task<bool> FailOrphanAsync(NutritionDispatch dispatch, CancellationToken ct)
        => WithLockedJobAsync(dispatch.JobId, null, (job, capture, permitted, now) =>
        {
            if (job.Status != ProcessingJobStatus.Running || job.DispatchGeneration != dispatch.Generation) return false;
            if (ValidateExecution(job, capture, permitted, now))
            {
                job.ExecutionGeneration++;
                Finish(job, ProcessingJobStatus.Failed, NutritionJobError.RecoveryMissing, now);
            }
            return true;
        }, ct);

    // These reads discover only opaque routing data. All subsequent reads and writes are scoped.
    internal async Task<NutritionDispatch?> FindDispatchAsync(Guid id, Guid? workspaceId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        return await DispatchProjection(db.NutritionJobs.IgnoreQueryFilters()
                .Where(row => row.Id == id && (workspaceId == null || row.WorkspaceId == workspaceId) &&
                    (row.Status == ProcessingJobStatus.Queued || row.Status == ProcessingJobStatus.RetryScheduled)))
            .SingleOrDefaultAsync(ct);
    }

    internal async Task<List<NutritionDispatch>> ReconciliationPageAsync(Guid? after, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var jobs = db.NutritionJobs.IgnoreQueryFilters().Where(row =>
            row.Status == ProcessingJobStatus.Queued || row.Status == ProcessingJobStatus.RetryScheduled ||
            row.Status == ProcessingJobStatus.Running);
        if (after is { } id) jobs = jobs.Where(row => row.Id.CompareTo(id) > 0);
        return await DispatchProjection(jobs.OrderBy(row => row.Id).Take(64)).ToListAsync(ct);
    }

    private static IQueryable<NutritionDispatch> DispatchProjection(IQueryable<NutritionJob> jobs)
        => jobs.Select(row => new NutritionDispatch(row.Id, row.Attempt, row.DispatchGeneration, row.Status, row.NextAttemptAt));

    private async Task<TResult> WithLockedJobAsync<TResult>(Guid id, Guid? requiredWorkspace,
        Func<NutritionJob, NutritionCapture?, bool, DateTimeOffset, TResult> mutate, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var route = await db.NutritionJobs.IgnoreQueryFilters()
            .Where(row => row.Id == id && (requiredWorkspace == null || row.WorkspaceId == requiredWorkspace))
            .Select(row => new { row.WorkspaceId, row.CaptureId, row.RequestedByUserId })
            .SingleOrDefaultAsync(ct);
        if (route is null) return default!;

        scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(route.WorkspaceId);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Lock active authorization before the capture and the job in the application's lock order.
        var permitted = await db.WorkspaceAccesses.FromSqlInterpolated($"""
                SELECT access.*
                FROM personal.workspace_accesses access
                JOIN personal.workspaces workspace ON workspace.id = access.workspace_id
                JOIN personal.asp_net_users principal ON principal.id = access.user_id
                WHERE access.workspace_id = {route.WorkspaceId} AND access.user_id = {route.RequestedByUserId}
                  AND access.is_active AND workspace.is_active AND principal.is_active
                FOR SHARE OF access, workspace, principal
                """).AsNoTracking().AnyAsync(ct);
        var capture = await db.NutritionCaptures.FromSqlInterpolated(
                $"SELECT * FROM personal.nutrition_captures WHERE workspace_id = {route.WorkspaceId} AND id = {route.CaptureId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        var job = await db.NutritionJobs.FromSqlInterpolated(
                $"SELECT * FROM personal.nutrition_jobs WHERE workspace_id = {route.WorkspaceId} AND id = {id} FOR UPDATE")
            .SingleAsync(ct);
        var result = mutate(job, capture, permitted, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    private static bool ValidateExecution(NutritionJob job, NutritionCapture? capture, bool permitted, DateTimeOffset now)
    {
        if (capture is not { Status: NutritionCaptureStatus.Draft } || capture.Version != job.CaptureVersion)
        {
            job.ExecutionGeneration++;
            Finish(job, ProcessingJobStatus.Cancelled, NutritionJobError.TargetChanged, now);
            return false;
        }
        if (!permitted)
        {
            job.ExecutionGeneration++;
            Finish(job, ProcessingJobStatus.Cancelled, NutritionJobError.AuthorizationRevoked, now);
            return false;
        }
        if (job.DeadlineAt <= now)
        {
            Finish(job, ProcessingJobStatus.Failed, NutritionJobError.DeadlineExpired, now);
            return false;
        }
        return true;
    }

    private static bool MatchesExecution(NutritionJob job, NutritionExecution execution)
        => job.Status == ProcessingJobStatus.Running && job.ExecutionGeneration == execution.Generation &&
           job.Attempt == execution.Attempt && job.CaptureId == execution.CaptureId;

    private static bool IsDispatchable(ProcessingJobStatus status)
        => status is ProcessingJobStatus.Queued or ProcessingJobStatus.RetryScheduled;

    private static void Finish(NutritionJob job, ProcessingJobStatus status, NutritionJobError? error, DateTimeOffset now)
    {
        job.Status = status;
        job.LastError = error;
        job.NextAttemptAt = null;
        job.UpdatedAt = now;
    }
}

using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Resolution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;

namespace bBasket.Infrastructure.Processing;

public sealed class ProcessingJobStore(IServiceScopeFactory scopes, TimeProvider clock)
{
    private static readonly TimeSpan JobDeadline = TimeSpan.FromMinutes(10);

    /// <summary>Invalidates active jobs inside the caller's receipt mutation transaction.</summary>
    public static async Task<Guid[]> FenceReceiptAsync(BasketDbContext db, Guid receiptId, Guid? draftId,
        DateTimeOffset now, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("The locked receipt transaction is required.");
        }

        var jobs = db.ProcessingJobs.Where(row => row.ReceiptId == receiptId &&
            (draftId == null || row.DraftId == draftId) &&
            (row.Status == ProcessingJobStatus.Queued || row.Status == ProcessingJobStatus.RetryScheduled ||
             row.Status == ProcessingJobStatus.Running));
        var ids = await jobs.Select(row => row.Id).ToArrayAsync(ct);
        await jobs.ExecuteUpdateAsync(update => update
            .SetProperty(row => row.Status, ProcessingJobStatus.Cancelled)
            .SetProperty(row => row.ExecutionGeneration, row => row.ExecutionGeneration + 1)
            .SetProperty(row => row.NextAttemptAt, (DateTimeOffset?)null)
            .SetProperty(row => row.Checkpoint, ProcessingCheckpoint.Completed)
            .SetProperty(row => row.LastError, (ProcessingError?)ProcessingError.TargetChanged)
            .SetProperty(row => row.UpdatedAt, now), ct);
        return ids;
    }

    internal Task<ProcessingExecution?> BeginAsync(ProcessingDispatch dispatch, bool recovering, CancellationToken ct)
        => WithLockedJobAsync<ProcessingExecution?>(dispatch.JobId, null, (_, job, receipt, draft, permitted, now) =>
        {
            if (job.Attempt != dispatch.Attempt || job.DispatchGeneration != dispatch.Generation ||
                !(IsDispatchable(job.Status) && job.NextAttemptAt <= now ||
                  recovering && job.Status == ProcessingJobStatus.Running))
            {
                return null;
            }

            if (!ValidateExecution(job, receipt, draft, permitted, now))
            {
                return null;
            }

            job.DeadlineAt ??= now + JobDeadline;
            if (job.CallsUsed >= job.CallBudget)
            {
                Finish(job, draft, ProcessingJobStatus.Failed, ProcessingError.BudgetExceeded, now);
                return null;
            }

            job.Status = ProcessingJobStatus.Running;
            job.ExecutionGeneration++;
            job.Checkpoint = ProcessingCheckpoint.Started;
            job.NextAttemptAt = null;
            job.UpdatedAt = now;
            return new ProcessingExecution(job.Id, job.WorkspaceId, job.DraftId, job.ExecutionGeneration,
                job.Attempt, job.CallsUsed, job.DeadlineAt.Value, job.ConfigurationVersion, job.Checkpoint, job.CallBudget, job.Kind);
        }, ct);

    /// <summary>Reserves one durable unit of the provider budget before any external call.</summary>
    public Task<bool> ReserveCallAsync(ProcessingExecution execution, CancellationToken cancellationToken = default)
        => WithLockedJobAsync(execution.JobId, execution.WorkspaceId, (_, job, receipt, draft, permitted, now) =>
        {
            if (!MatchesExecution(job, execution) ||
                !ValidateExecution(job, receipt, draft, permitted, now))
            {
                return false;
            }

            if (job.CallsUsed >= job.CallBudget)
            {
                Finish(job, draft, ProcessingJobStatus.Failed, ProcessingError.BudgetExceeded, now);
                return false;
            }

            job.CallsUsed++;
            job.UpdatedAt = now;
            return true;
        }, cancellationToken);

    /// <summary>
    /// Fixes the job's call budget from the segmentation, which is only known to the extraction stage. The value is a
    /// deterministic function of the segment count and configuration, applied only before the job has spent any call
    /// (first attempt, zero calls used), so retries and recoveries after spending never change it. Returns the persisted
    /// budget, or null when the execution is stale.
    /// </summary>
    internal Task<int?> FixCallBudgetAsync(ProcessingExecution execution, int desired, CancellationToken ct)
        => WithLockedJobAsync<int?>(execution.JobId, execution.WorkspaceId, (_, job, receipt, draft, permitted, now) =>
        {
            if (!MatchesExecution(job, execution) || !ValidateExecution(job, receipt, draft, permitted, now)) return null;
            if (job.Attempt == 1 && job.CallsUsed == 0)
            {
                job.CallBudget = Math.Clamp(desired, 1, ReceiptExtractionBudget.AbsoluteMaxCalls);
                job.UpdatedAt = now;
            }
            return job.CallBudget;
        }, ct);

    /// <summary>
    /// G4c (ADR-37): fixes the page space of the job once (the first call wins, later ones never change it) and returns the
    /// stored value; null when the execution is no longer valid.
    /// </summary>
    internal Task<string?> PinPageSpaceAsync(ProcessingExecution execution, string pageSpaceJson, CancellationToken ct)
        => WithLockedJobAsync<string?>(execution.JobId, execution.WorkspaceId, (_, job, receipt, draft, permitted, now) =>
        {
            if (!MatchesExecution(job, execution) || !ValidateExecution(job, receipt, draft, permitted, now)) return null;
            if (job.PageSpaceJson is null)
            {
                job.PageSpaceJson = pageSpaceJson;
                job.UpdatedAt = now;
            }
            return job.PageSpaceJson;
        }, ct);

    internal Task<bool> RecordExtractionSegmentAsync(ProcessingExecution execution, ReceiptSegmentObservation observation,
        CancellationToken ct)
        => WithLockedJobAsync(execution.JobId, execution.WorkspaceId, (db, job, receipt, draft, permitted, now) =>
        {
            if (!MatchesExecution(job, execution) || !ValidateExecution(job, receipt, draft, permitted, now)) return false;
            db.ReceiptExtractionSegments.Add(new ReceiptExtractionSegment
            {
                WorkspaceId = job.WorkspaceId, ReceiptId = job.ReceiptId, DraftId = job.DraftId, JobId = job.Id,
                PageIndex = observation.Geometry.PageIndex, SegmentIndex = observation.Geometry.SegmentIndex,
                ParsedJson = JsonSerializer.Serialize(observation, JsonSerializerOptions.Web)
            });
            return true;
        }, ct);

    /// <summary>
    /// First checkpoint of the pipeline: applies the extraction to the draft and keeps the job running for the routing step.
    /// Rejected (the job is cancelled by the same validation as any other commit) when the draft or job generation changed.
    /// The extraction review row is the durable marker: a retry or crash recovery after this commit never extracts again.
    /// </summary>
    internal Task<bool> ApplyExtractionAsync(ProcessingExecution execution, ReceiptExtractionOutput extraction, CancellationToken ct)
        => WithLockedJobAsync(execution.JobId, execution.WorkspaceId, (db, job, receipt, draft, permitted, now) =>
        {
            if (!MatchesExecution(job, execution) || !ValidateExecution(job, receipt, draft, permitted, now)) return false;
            if (job.ExtractionApplied) return true;
            ReceiptExtractionMapper.Apply(db, draft, job, extraction, now);
            job.UpdatedAt = now;
            return true;
        }, ct);

    /// <summary>Second checkpoint: the ProductResolver outcome, stored in the review row bound to the draft input version.</summary>
    internal Task<bool> SaveResolutionCheckpointAsync(ProcessingExecution execution, ReceiptResolutionReview checkpoint,
        CancellationToken ct)
        => WithLockedJobAsync(execution.JobId, execution.WorkspaceId, (db, job, receipt, draft, permitted, now) =>
        {
            if (!MatchesExecution(job, execution) || !ValidateExecution(job, receipt, draft, permitted, now) ||
                checkpoint.InputDraftVersion != draft.Version) return false;
            ReceiptResolutionApplier.Store(db, job, checkpoint);
            job.UpdatedAt = now;
            return true;
        }, ct);

    // True only when this commit created a retry that Quartz should schedule.
    internal Task<bool> CompleteAsync(ProcessingExecution execution, ProcessingResult result, CancellationToken ct)
        => WithLockedJobAsync(execution.JobId, execution.WorkspaceId, (db, job, receipt, draft, permitted, now) =>
        {
            if (!MatchesExecution(job, execution) ||
                !ValidateExecution(job, receipt, draft, permitted, now))
            {
                return false;
            }

            if (result.Outcome == ProcessingOutcome.TransientFailure && job.Attempt < 3 && job.CallsUsed < job.CallBudget)
            {
                var wait = TimeSpan.FromSeconds(job.Attempt == 1 ? 10 : 60);
                if (result.RetryAfter is { } providerWait && providerWait > wait)
                {
                    wait = providerWait;
                }

                if (wait < job.DeadlineAt!.Value - now)
                {
                    job.Attempt++;
                    job.DispatchGeneration++;
                    job.Status = ProcessingJobStatus.RetryScheduled;
                    job.NextAttemptAt = now + wait;
                    job.LastError = ProcessingError.Transient;
                    job.UpdatedAt = now;
                    return true;
                }

                if (result.Extraction is { } partial && !job.ExtractionApplied) ApplyOrRecord(db, draft, job, partial, now);
                Finish(job, draft, ProcessingJobStatus.Failed, ProcessingError.DeadlineExpired, now, review: HasRead(result.Extraction));
                return false;
            }

            if (result.Extraction is { } extraction && !job.ExtractionApplied) ApplyOrRecord(db, draft, job, extraction, now);

            switch (result.Outcome)
            {
                case ProcessingOutcome.Succeeded:
                    // The result is bound to the draft version the job started from; ValidateExecution above already rejected
                    // any other version, so a late resolution can neither assign a store nor set a product.
                    var changedDraft = false;
                    if (result.Resolution is { } resolution && resolution.InputDraftVersion == draft.Version)
                        changedDraft = ReceiptResolutionApplier.Apply(db, draft, job, resolution);
                    Finish(job, draft, ProcessingJobStatus.Succeeded, null, now);
                    // A resolution-only job leaves the draft editable; its version moves only when the draft content changed
                    // (a store or a verified product was applied), so the owner's ETag stays valid otherwise.
                    if (job.Kind == ProcessingJobKind.Resolution && changedDraft)
                    {
                        draft.Version++;
                        draft.UpdatedAt = now;
                    }
                    break;
                case ProcessingOutcome.TransientFailure:
                    // Retries exhausted with nothing read: the provider kept failing, which is the cause worth showing.
                    var error = job.CallsUsed >= job.CallBudget ? ProcessingError.BudgetExceeded
                        : result.Extraction is not null && !HasRead(result.Extraction) ? ProcessingError.ProviderFailure : ProcessingError.Transient;
                    Finish(job, draft, ProcessingJobStatus.Failed, error, now, review: HasRead(result.Extraction));
                    break;
                default:
                    Finish(job, draft, ProcessingJobStatus.Failed, result.Error ?? ProcessingError.StageFailed, now,
                        review: HasRead(result.Extraction));
                    break;
            }
            return false;
        }, ct);

    /// <summary>True when at least one segment was read: only then is there anything to review.</summary>
    private static bool HasRead(ReceiptExtractionOutput? extraction) => extraction?.Segments.Any(item => item.Value is not null) == true;

    // An extraction that read nothing is never applied and writes no review row: the row would become the latest applied
    // extraction of the draft (evidence, suggested names, store code, recompute) and shadow a previous good one. The failed
    // segments stay in receipt_extraction_segments and the cause on the job; the draft ends Failed.
    private static void ApplyOrRecord(BasketDbContext db, ReceiptDraft draft, ProcessingJob job, ReceiptExtractionOutput extraction,
        DateTimeOffset now)
    {
        if (HasRead(extraction)) ReceiptExtractionMapper.Apply(db, draft, job, extraction, now);
    }

    internal Task<bool> CancelAsync(Guid jobId, Guid workspaceId, CancellationToken ct)
        => WithLockedJobAsync(jobId, workspaceId, (_, job, receipt, draft, _, now) =>
        {
            if (!IsDispatchable(job.Status) && job.Status != ProcessingJobStatus.Running)
            {
                return false;
            }

            job.ExecutionGeneration++;
            Finish(job, IsCurrent(job, receipt, draft) ? draft : null, ProcessingJobStatus.Cancelled, null, now);
            return true;
        }, ct);

    internal Task<bool> FailOrphanAsync(ProcessingDispatch dispatch, CancellationToken ct)
        => WithLockedJobAsync(dispatch.JobId, null, (_, job, receipt, draft, permitted, now) =>
        {
            if (job.Status != ProcessingJobStatus.Running || job.DispatchGeneration != dispatch.Generation)
            {
                return false;
            }

            if (ValidateExecution(job, receipt, draft, permitted, now))
            {
                job.ExecutionGeneration++;
                Finish(job, draft, ProcessingJobStatus.Failed, ProcessingError.RecoveryMissing, now);
            }
            return true;
        }, ct);

    // These reads discover only opaque routing data. All subsequent reads and writes are scoped.
    internal async Task<ProcessingDispatch?> FindDispatchAsync(Guid id, Guid? workspaceId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        return await DispatchProjection(db.ProcessingJobs.IgnoreQueryFilters()
                .Where(row => row.Id == id && (workspaceId == null || row.WorkspaceId == workspaceId) &&
                    (row.Status == ProcessingJobStatus.Queued || row.Status == ProcessingJobStatus.RetryScheduled)))
            .SingleOrDefaultAsync(ct);
    }

    internal async Task<List<ProcessingDispatch>> ReconciliationPageAsync(Guid? after, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var jobs = db.ProcessingJobs.IgnoreQueryFilters().Where(row =>
            row.Status == ProcessingJobStatus.Queued || row.Status == ProcessingJobStatus.RetryScheduled ||
            row.Status == ProcessingJobStatus.Running);

        if (after is { } id)
        {
            jobs = jobs.Where(row => row.Id.CompareTo(id) > 0);
        }

        return await DispatchProjection(jobs.OrderBy(row => row.Id).Take(64)).ToListAsync(ct);
    }

    private static IQueryable<ProcessingDispatch> DispatchProjection(IQueryable<ProcessingJob> jobs)
        => jobs.Select(row => new ProcessingDispatch(row.Id, row.Attempt, row.DispatchGeneration, row.Status, row.NextAttemptAt));

    private async Task<TResult> WithLockedJobAsync<TResult>(
        Guid id, Guid? requiredWorkspace,
        Func<BasketDbContext, ProcessingJob, Receipt, ReceiptDraft, bool, DateTimeOffset, TResult> mutate,
        CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var route = await db.ProcessingJobs.IgnoreQueryFilters()
            .Where(row => row.Id == id && (requiredWorkspace == null || row.WorkspaceId == requiredWorkspace))
            .Select(row => new { row.WorkspaceId, row.ReceiptId, row.DraftId, row.RequestedByUserId })
            .SingleOrDefaultAsync(ct);
        if (route is null)
        {
            return default!;
        }

        scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(route.WorkspaceId);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Lock active authorization before the receipt, draft, and job in the application's lock order.
        var permitted = await db.WorkspaceAccesses.FromSqlInterpolated($"""
                SELECT access.*
                FROM personal.workspace_accesses access
                JOIN personal.workspaces workspace ON workspace.id = access.workspace_id
                JOIN personal.asp_net_users principal ON principal.id = access.user_id
                WHERE access.workspace_id = {route.WorkspaceId} AND access.user_id = {route.RequestedByUserId}
                  AND access.is_active AND workspace.is_active AND principal.is_active
                FOR SHARE OF access, workspace, principal
                """).AsNoTracking().AnyAsync(ct);
        var receipt = await db.Receipts.FromSqlInterpolated(
                $"SELECT * FROM personal.receipts WHERE workspace_id = {route.WorkspaceId} AND id = {route.ReceiptId} FOR UPDATE")
            .SingleAsync(ct);
        var draft = await db.ReceiptDrafts.FromSqlInterpolated(
                $"SELECT * FROM personal.receipt_drafts WHERE workspace_id = {route.WorkspaceId} AND receipt_id = {route.ReceiptId} AND id = {route.DraftId} FOR UPDATE")
            .SingleAsync(ct);
        var job = await db.ProcessingJobs.FromSqlInterpolated(
                $"SELECT * FROM processing.jobs WHERE workspace_id = {route.WorkspaceId} AND id = {id} FOR UPDATE")
            .SingleAsync(ct);
        job.ExtractionApplied = await db.ReceiptDraftExtractions.AnyAsync(row => row.JobId == id, ct);
        var result = mutate(db, job, receipt, draft, permitted, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    private static bool ValidateExecution(
        ProcessingJob job, Receipt receipt, ReceiptDraft draft, bool permitted, DateTimeOffset now)
    {
        if (!IsCurrent(job, receipt, draft))
        {
            job.ExecutionGeneration++;
            Finish(job, null, ProcessingJobStatus.Cancelled, ProcessingError.TargetChanged, now);
            return false;
        }

        if (!permitted)
        {
            job.ExecutionGeneration++;
            Finish(job, null, ProcessingJobStatus.Cancelled, ProcessingError.AuthorizationRevoked, now);
            return false;
        }

        if (job.DeadlineAt <= now)
        {
            Finish(job, draft, ProcessingJobStatus.Failed, ProcessingError.DeadlineExpired, now);
            return false;
        }

        return true;
    }

    // An Extraction job owns the draft (status Processing). A Resolution job runs on an editable draft: any edit moves the
    // version and fences the job out (a result for another version is never applied).
    private static bool IsCurrent(ProcessingJob job, Receipt receipt, ReceiptDraft draft)
        => receipt.Status != ReceiptStatus.Voided && receipt.WorkingDraftId == draft.Id && draft.Version == job.DraftVersion &&
           (job.Kind == ProcessingJobKind.Resolution
               ? draft.Status is ReceiptDraftStatus.Draft or ReceiptDraftStatus.NeedsReview or ReceiptDraftStatus.Failed
               : draft.Status == ReceiptDraftStatus.Processing);

    private static bool MatchesExecution(ProcessingJob job, ProcessingExecution execution)
        => job.Status == ProcessingJobStatus.Running && job.ExecutionGeneration == execution.Generation &&
           job.Attempt == execution.Attempt && job.DraftId == execution.DraftId;

    private static bool IsDispatchable(ProcessingJobStatus status)
        => status is ProcessingJobStatus.Queued or ProcessingJobStatus.RetryScheduled;

    private static void Finish(
        ProcessingJob job, ReceiptDraft? draft, ProcessingJobStatus status, ProcessingError? error, DateTimeOffset now,
        bool review = false)
    {
        job.Status = status;
        job.LastError = error;
        job.Checkpoint = ProcessingCheckpoint.Completed;
        job.NextAttemptAt = null;
        job.UpdatedAt = now;
        if (draft is not null && job.Kind == ProcessingJobKind.Extraction)
        {
            // A job that ends after its extraction was applied leaves the draft for review, whatever stopped it.
            draft.Status = status == ProcessingJobStatus.Failed && !review && !job.ExtractionApplied
                ? ReceiptDraftStatus.Failed : ReceiptDraftStatus.NeedsReview;
            draft.UpdatedAt = now;
            draft.Version++;
        }
    }
}

internal sealed record ProcessingDispatch(
    Guid JobId, int Attempt, long Generation, ProcessingJobStatus Status, DateTimeOffset? NotBefore);

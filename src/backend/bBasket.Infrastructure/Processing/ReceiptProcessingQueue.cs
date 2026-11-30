using bBasket.Infrastructure.Persistence;

namespace bBasket.Infrastructure.Processing;

public sealed class ReceiptProcessingQueue(
    BasketDbContext db,
    WorkspaceScope workspace,
    ProcessingJobDispatcher dispatcher,
    ProcessingJobStore store,
    TimeProvider clock)
{
    /// <summary>Adds the job to the transaction that persists the working draft.</summary>
    public Guid Add(ReceiptDraft draft, Guid actorId, string configurationVersion = "m1-stub-v1")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configurationVersion);
        if (configurationVersion.Length > 64 || draft.WorkspaceId != workspace.WorkspaceId ||
            draft.Id == Guid.Empty || draft.ReceiptId == Guid.Empty ||
            draft.Status != ReceiptDraftStatus.Processing || draft.Version < 1 || actorId == Guid.Empty)
        {
            throw new ArgumentException("The job requires a scoped, versioned processing draft and actor.");
        }

        var now = clock.GetUtcNow();
        var job = new ProcessingJob
        {
            Id = Guid.NewGuid(),
            WorkspaceId = draft.WorkspaceId,
            ReceiptId = draft.ReceiptId,
            DraftId = draft.Id,
            DraftVersion = draft.Version,
            RequestedByUserId = actorId,
            ConfigurationVersion = configurationVersion,
            CreatedAt = now,
            UpdatedAt = now,
            NextAttemptAt = now
        };
        db.ProcessingJobs.Add(job);
        return job.Id;
    }

    /// <summary>Resolves the processing configuration and stages the job in the caller's transaction.</summary>
    public Task<Guid> AddAsync(ReceiptDraft draft, Guid actorId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Add(draft, actorId));
    }

    /// <summary>Schedules a job already committed with its draft.</summary>
    public Task DispatchAfterCommitAsync(Guid jobId, CancellationToken cancellationToken = default)
        => dispatcher.DispatchScopedAsync(jobId, RequireWorkspace(), cancellationToken);

    public async Task<bool> CancelAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        if (!await store.CancelAsync(jobId, RequireWorkspace(), cancellationToken))
        {
            return false;
        }

        await dispatcher.InterruptAsync(jobId, cancellationToken);
        return true;
    }

    private Guid RequireWorkspace() => workspace.WorkspaceId
        ?? throw new InvalidOperationException("A workspace is required for receipt processing.");
}

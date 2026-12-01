using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Ai;

namespace bBasket.Infrastructure.Processing;

public sealed class ReceiptProcessingQueue(
    BasketDbContext db,
    WorkspaceScope workspace,
    ProcessingJobDispatcher dispatcher,
    ProcessingJobStore store,
    TimeProvider clock,
    AiConfigurationStore? aiConfiguration = null)
{
    /// <summary>Pins the current AI configuration before adding the job to the draft transaction.</summary>
    public async Task<Guid> AddAsync(ReceiptDraft draft, Guid actorId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var pin = aiConfiguration is null ? "m1-stub-v1" : await aiConfiguration.PinCurrentAsync(cancellationToken);
        return Add(draft, actorId, pin);
    }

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

    /// <summary>
    /// Adds a resolution-only job (X3 recompute) to the transaction of an editable draft. The caller has already moved the draft
    /// version, so the job is bound to that version: any later edit fences it out. No extraction, no transcription.
    /// </summary>
    public async Task<Guid> AddResolutionAsync(ReceiptDraft draft, Guid actorId, IReadOnlyCollection<Guid>? lineIdentityIds,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (draft.WorkspaceId != workspace.WorkspaceId || draft.Id == Guid.Empty || draft.ReceiptId == Guid.Empty ||
            draft.Status is not (ReceiptDraftStatus.Draft or ReceiptDraftStatus.NeedsReview or ReceiptDraftStatus.Failed) ||
            draft.Version < 1 || actorId == Guid.Empty)
        {
            throw new ArgumentException("The job requires a scoped, versioned, editable draft and an actor.");
        }

        var pin = aiConfiguration is null ? "m1-stub-v1" : await aiConfiguration.PinCurrentAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var job = new ProcessingJob
        {
            Id = Guid.NewGuid(), WorkspaceId = draft.WorkspaceId, ReceiptId = draft.ReceiptId, DraftId = draft.Id,
            DraftVersion = draft.Version, Kind = ProcessingJobKind.Resolution, RequestedByUserId = actorId,
            RequestJson = lineIdentityIds is { Count: > 0 }
                ? System.Text.Json.JsonSerializer.Serialize(new { lineIdentityIds }, System.Text.Json.JsonSerializerOptions.Web) : null,
            ConfigurationVersion = pin, CreatedAt = now, UpdatedAt = now, NextAttemptAt = now
        };
        db.ProcessingJobs.Add(job);
        return job.Id;
    }

    /// <summary>Schedules a job already committed with its draft.</summary>
    public Task DispatchAfterCommitAsync(Guid jobId, CancellationToken cancellationToken = default)
        => dispatcher.DispatchScopedAsync(jobId, RequireWorkspace(), cancellationToken);

    public async Task InterruptAfterCommitAsync(IEnumerable<Guid> jobIds, CancellationToken cancellationToken = default)
    {
        foreach (var id in jobIds)
        {
            await dispatcher.InterruptAsync(id, cancellationToken);
        }
    }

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

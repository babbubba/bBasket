using System.ComponentModel.DataAnnotations.Schema;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Resolution;

namespace bBasket.Infrastructure.Processing;

public sealed class ProcessingJob : IWorkspaceOwned
{
    public Guid Id { get; internal init; }
    public Guid WorkspaceId { get; internal init; }
    public Guid ReceiptId { get; internal init; }
    public Guid DraftId { get; internal init; }
    public long DraftVersion { get; internal init; }
    /// <summary>Extraction (the pipeline: extraction then routing) or Resolution (X3: routing only, on a draft that stays editable).</summary>
    public ProcessingJobKind Kind { get; internal init; } = ProcessingJobKind.Extraction;
    /// <summary>Request data of a Resolution job (JSON: the line identities to recompute); null for an Extraction job.</summary>
    public string? RequestJson { get; internal init; }
    public Guid RequestedByUserId { get; internal init; }
    public required string ConfigurationVersion { get; init; }
    public ProcessingJobStatus Status { get; internal set; }
    public int Attempt { get; internal set; } = 1;
    public long DispatchGeneration { get; internal set; } = 1;
    public long ExecutionGeneration { get; internal set; }
    /// <summary>Provider calls allowed for the job. Starts at the default and is fixed once from the extraction segmentation.</summary>
    public int CallBudget { get; internal set; } = 8;
    public int CallsUsed { get; internal set; }
    /// <summary>
    /// G4c (ADR-37): the page space every page of an extraction job is read in (JSON array of <c>PageSpacePin</c>: current
    /// derivative, or normalized derivative of a given geometry version and hash), fixed once before the first segment and reused
    /// by every attempt, so checkpoints always match the plan. Null until fixed and for jobs created before G4c.
    /// </summary>
    public string? PageSpaceJson { get; internal set; }
    public ProcessingCheckpoint Checkpoint { get; internal set; }
    public ProcessingError? LastError { get; internal set; }
    public DateTimeOffset? NextAttemptAt { get; internal set; }
    public DateTimeOffset? DeadlineAt { get; internal set; }
    public DateTimeOffset CreatedAt { get; internal init; }
    public DateTimeOffset UpdatedAt { get; internal set; }

    /// <summary>
    /// True when the extraction checkpoint of this job is already applied to the draft (its review row exists). Loaded under the
    /// job lock, never stored: a job that ends after that point leaves the draft for review instead of failing it.
    /// </summary>
    [NotMapped]
    internal bool ExtractionApplied { get; set; }
}

public enum ProcessingJobKind { Extraction, Resolution }
public enum ProcessingJobStatus { Queued, Running, RetryScheduled, Succeeded, Failed, Cancelled }
public enum ProcessingCheckpoint { Queued, Started, Completed }
public enum ProcessingError
{
    TargetChanged, AuthorizationRevoked, Transient, StageFailed, BudgetExceeded, DeadlineExpired, RecoveryMissing,
    /// <summary>No segment could be read because the provider has no endpoint compliant with the data policy for the model.</summary>
    NoCompliantEndpoint,
    /// <summary>No segment could be read: the model spent the generation budget reasoning and returned no answer.</summary>
    ReasoningBudgetExhausted,
    /// <summary>No segment could be read: the answer was cut at the generation budget (truncated).</summary>
    ExtractionTruncated,
    /// <summary>No segment could be read: the answer did not satisfy the contract (malformed JSON, schema or references).</summary>
    InvalidOutput,
    /// <summary>No segment could be read: the provider failed (error, unavailable, unsupported capability) without a transient retry.</summary>
    ProviderFailure
}
public enum ProcessingOutcome { Succeeded, TransientFailure, Failed }

public sealed record ProcessingExecution(
    Guid JobId,
    Guid WorkspaceId,
    Guid DraftId,
    long Generation,
    int Attempt,
    int CallsUsed,
    DateTimeOffset DeadlineAt,
    string ConfigurationVersion,
    ProcessingCheckpoint Checkpoint,
    int CallBudget = 8,
    ProcessingJobKind Kind = ProcessingJobKind.Extraction);

/// <param name="Error">Specific cause of a <see cref="ProcessingOutcome.Failed"/> outcome; null = the generic StageFailed.</param>
public readonly record struct ProcessingResult(ProcessingOutcome Outcome, TimeSpan? RetryAfter = null,
    ReceiptExtractionOutput? Extraction = null, ReceiptResolutionReview? Resolution = null, ProcessingError? Error = null);

public interface IReceiptProcessingStage
{
    Task<ProcessingResult> ExecuteAsync(ProcessingExecution execution, CancellationToken cancellationToken);
}

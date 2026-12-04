using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;
using static bBasket.Infrastructure.Persistence.BasketDbContext;

namespace bBasket.Infrastructure.NutritionExtraction;

public enum NutritionJobError
{
    /// <summary>The owner edited, submitted or discarded the capture, or its version otherwise moved on: the late result is rejected.</summary>
    TargetChanged,
    AuthorizationRevoked,
    /// <summary>The provider kept failing transiently until attempts or the budget ran out.</summary>
    ProviderUnavailable,
    /// <summary>The model answered twice with output that does not satisfy the contract.</summary>
    InvalidOutput,
    /// <summary>A valid answer without a single usable nutrient value (or a label with no table).</summary>
    NothingExtracted,
    BudgetExceeded,
    DeadlineExpired,
    ImageUnavailable,
    StageFailed,
    RecoveryMissing,
    /// <summary>The provider has no endpoint compliant with the data policy for the pinned model: retrying cannot help.</summary>
    NoCompliantEndpoint
}

/// <summary>
/// Extraction job of one photo capture. One row per capture: it pins the AI configuration at enqueue time, carries the
/// durable call budget and the generation fences, and holds the sanitized report (coverage, evidence, notes) of the
/// result. The extracted table itself is written to the capture's private draft in the same transaction that ends the job.
/// </summary>
public sealed class NutritionJob : IWorkspaceOwned
{
    public Guid Id { get; internal init; }
    public Guid WorkspaceId { get; internal init; }
    public Guid CaptureId { get; internal init; }
    /// <summary>Capture version the job started from: a result is applied only while the capture still has this version.</summary>
    public long CaptureVersion { get; internal init; }
    public Guid RequestedByUserId { get; internal init; }
    public required string ConfigurationVersion { get; init; }
    public ProcessingJobStatus Status { get; internal set; }
    public int Attempt { get; internal set; } = 1;
    public long DispatchGeneration { get; internal set; } = 1;
    public long ExecutionGeneration { get; internal set; }
    /// <summary>Provider calls allowed: one for all label images, plus one retry for invalid output.</summary>
    public int CallBudget { get; internal set; } = NutritionExtractionDefaults.CallBudget;
    public int CallsUsed { get; internal set; }
    public NutritionJobError? LastError { get; internal set; }
    public DateTimeOffset? NextAttemptAt { get; internal set; }
    public DateTimeOffset? DeadlineAt { get; internal set; }
    public required string IdempotencyKeyHash { get; init; }
    public required string PayloadHash { get; init; }
    /// <summary>Serialized <see cref="NutritionExtractionReport"/>; private to the owner and never logged.</summary>
    public string? ReportJson { get; internal set; }
    public DateTimeOffset CreatedAt { get; internal init; }
    public DateTimeOffset UpdatedAt { get; internal set; }
}

public static class NutritionExtractionDefaults
{
    public const int CallBudget = 2;
    public const int MaxImages = 3;
    public const long MaxUploadBytes = 24 * 1024 * 1024;
    public static readonly TimeSpan Deadline = TimeSpan.FromMinutes(10);
}

internal static class NutritionJobModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<NutritionJob>(job =>
        {
            job.ToTable("nutrition_jobs", Personal, table =>
            {
                table.HasCheckConstraint("ck_nutrition_jobs_counters",
                    "attempt BETWEEN 1 AND 3 AND capture_version > 0 AND dispatch_generation > 0 AND execution_generation >= 0 AND calls_used BETWEEN 0 AND call_budget AND call_budget BETWEEN 1 AND 8");
                table.HasCheckConstraint("ck_nutrition_jobs_due",
                    """
                    (status IN ('Queued', 'RetryScheduled') AND next_attempt_at IS NOT NULL)
                    OR (status IN ('Running', 'Succeeded', 'Failed', 'Cancelled') AND next_attempt_at IS NULL)
                    """);
            });
            job.Property(row => row.Status).HasConversion<string>().HasMaxLength(24).IsConcurrencyToken();
            job.Property(row => row.LastError).HasConversion<string>().HasMaxLength(32);
            job.Property(row => row.ConfigurationVersion).HasMaxLength(64);
            job.Property(row => row.IdempotencyKeyHash).HasMaxLength(64);
            job.Property(row => row.PayloadHash).HasMaxLength(64);
            job.Property(row => row.ReportJson).HasColumnType("jsonb");
            job.Property(row => row.ExecutionGeneration).IsConcurrencyToken();
            job.HasIndex(row => row.CaptureId).IsUnique().HasDatabaseName("ux_nutrition_jobs_capture");
            job.HasIndex(row => new { row.WorkspaceId, row.RequestedByUserId, row.IdempotencyKeyHash }).IsUnique()
                .HasDatabaseName("ux_nutrition_jobs_idempotency");
            job.HasIndex(row => new { row.Status, row.NextAttemptAt, row.Id });
            job.HasOne<NutritionCapture>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.CaptureId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_nutrition_jobs_capture");
            job.HasOne<WorkspaceAccess>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, UserId = row.RequestedByUserId })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_nutrition_jobs_actor");
        });
    }
}

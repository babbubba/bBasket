using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Infrastructure.Processing;

internal static class ProcessingModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<ProcessingJob>(job =>
        {
            job.ToTable("jobs", "processing", table =>
            {
                table.HasCheckConstraint("ck_processing_jobs_counters",
                    "attempt BETWEEN 1 AND 3 AND draft_version > 0 AND dispatch_generation > 0 AND execution_generation >= 0 AND calls_used BETWEEN 0 AND call_budget AND call_budget BETWEEN 1 AND 64");
                table.HasCheckConstraint("ck_processing_jobs_due",
                    """
                    (status IN ('Queued', 'RetryScheduled') AND next_attempt_at IS NOT NULL)
                    OR (status IN ('Running', 'Succeeded', 'Failed', 'Cancelled') AND next_attempt_at IS NULL)
                    """);
            });
            job.Property(row => row.Status).HasConversion<string>().HasMaxLength(24).IsConcurrencyToken();
            job.Property(row => row.Checkpoint).HasConversion<string>().HasMaxLength(24);
            job.Property(row => row.Kind).HasConversion<string>().HasMaxLength(16).HasDefaultValue(ProcessingJobKind.Extraction);
            job.Property(row => row.RequestJson).HasColumnType("text");
            job.Property(row => row.PageSpaceJson).HasColumnType("jsonb");
            job.Property(row => row.LastError).HasConversion<string>().HasMaxLength(32);
            job.Property(row => row.ConfigurationVersion).HasMaxLength(64);
            job.Property(row => row.ExecutionGeneration).IsConcurrencyToken();
            job.HasIndex(row => new { row.WorkspaceId, row.ReceiptId, row.DraftId, row.DraftVersion })
                .IsUnique().HasDatabaseName("ux_processing_job_draft_version");
            job.HasIndex(row => new { row.Status, row.NextAttemptAt, row.Id });
            job.HasOne<ReceiptDraft>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.DraftId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_processing_jobs_draft");
            job.HasOne<WorkspaceAccess>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, UserId = row.RequestedByUserId })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_processing_jobs_actor");
        });
    }
}

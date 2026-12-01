using Microsoft.EntityFrameworkCore;

namespace bBasket.Infrastructure.Persistence;

public sealed class ReceiptLifecycleAudit : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid? DraftId { get; set; }
    public Guid? RevisionId { get; set; }
    public Guid ActorId { get; set; }
    public ReceiptLifecycleAction Action { get; set; }
    public long ReceiptVersion { get; set; }
    public long? DraftVersion { get; set; }
    public string? Reason { get; set; }
    public string? CoverageAttestation { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public enum ReceiptLifecycleAction { Confirmed, Revised, Reprocessed, DraftCancelled, Voided, Relinked }

internal static class ReceiptPublicationModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<ReceiptDraft>()
            .HasOne<ReceiptDraft>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.PreviousWorkingDraftId })
            .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_receipt_draft_previous_working");

        model.Entity<ReceiptRevision>()
            .HasOne<ReceiptDraft>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.PublishedFromDraftId })
            .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_receipt_revision_origin_draft");

        model.Entity<ReceiptLifecycleAudit>(audit =>
        {
            audit.ToTable("receipt_lifecycle_audit", BasketDbContext.Personal, table =>
            {
                table.HasCheckConstraint("ck_receipt_lifecycle_versions",
                    "receipt_version > 0 AND (draft_version IS NULL OR draft_version > 0)");
                table.HasCheckConstraint("ck_receipt_lifecycle_action",
                    "action IN ('Confirmed', 'Revised', 'Reprocessed', 'DraftCancelled', 'Voided', 'Relinked')");
            });
            audit.Property(row => row.Action).HasConversion<string>().HasMaxLength(24);
            audit.Property(row => row.Reason).HasMaxLength(400);
            audit.Property(row => row.CoverageAttestation).HasMaxLength(400);
            audit.HasIndex(row => new { row.WorkspaceId, row.ReceiptId, row.ReceiptVersion }).IsUnique();
            audit.HasOne<Receipt>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_receipt_lifecycle_receipt");
            audit.HasOne<ReceiptDraft>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.DraftId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_receipt_lifecycle_draft");
            audit.HasOne<ReceiptRevision>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.RevisionId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_receipt_lifecycle_revision");
            audit.HasOne<WorkspaceAccess>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, UserId = row.ActorId })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_receipt_lifecycle_actor");
        });
    }
}

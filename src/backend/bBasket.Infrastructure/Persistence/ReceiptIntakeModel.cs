using Microsoft.EntityFrameworkCore;
using static bBasket.Infrastructure.Persistence.BasketDbContext;

namespace bBasket.Infrastructure.Persistence;

internal static class ReceiptIntakeModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<ReceiptDraft>(draft =>
        {
            draft.Property(row => row.FiscalFingerprint).HasMaxLength(64);
            draft.HasIndex(row => new { row.WorkspaceId, row.FiscalFingerprint })
                .HasFilter("fiscal_fingerprint IS NOT NULL");
        });
        model.Entity<ReceiptRevision>(revision =>
        {
            revision.Property(row => row.FiscalFingerprint).HasMaxLength(64);
            revision.HasIndex(row => new { row.WorkspaceId, row.FiscalFingerprint })
                .HasFilter("fiscal_fingerprint IS NOT NULL");
        });
        model.Entity<ReceiptLineVersion>(line =>
        {
            line.Property(row => row.ManualDescription).HasMaxLength(400);
            line.Property(row => row.ManualUnitPrice).HasPrecision(18, 4);
            line.Property(row => row.ManualLineAmount).HasPrecision(18, 2);
            line.HasOne<RawPrintedFragment>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.ManualSourceFragmentId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_receipt_line_manual_source");
        });
        model.Entity<ReceiptOperation>(operation =>
        {
            operation.ToTable("receipt_operations", Personal);
            operation.HasKey(row => new { row.WorkspaceId, row.ActorId, row.Operation, row.KeyHash });
            operation.Property(row => row.Operation).HasMaxLength(48);
            operation.Property(row => row.KeyHash).HasMaxLength(64);
            operation.Property(row => row.PayloadHash).HasMaxLength(64);
            operation.Property(row => row.ResultJson).HasColumnType("jsonb");
            operation.HasIndex(row => row.ExpiresAt);
            operation.HasOne<WorkspaceAccess>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, UserId = row.ActorId })
                .OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ReceiptDuplicateAudit>(audit =>
        {
            audit.ToTable("receipt_duplicate_audit", Personal, table =>
            {
                table.HasCheckConstraint("ck_receipt_duplicate_audit_targets", "receipt_id <> candidate_receipt_id");
                table.HasCheckConstraint("ck_receipt_duplicate_audit_reason", "btrim(reason) <> '' AND draft_version > 0");
                table.HasCheckConstraint("ck_receipt_duplicate_audit_pages", "pages_merged >= 0");
            });
            audit.Property(row => row.Fingerprint).HasMaxLength(64);
            audit.Property(row => row.Resolution).HasConversion<string>().HasMaxLength(24);
            audit.Property(row => row.Reason).HasMaxLength(400);
            audit.HasIndex(row => new { row.WorkspaceId, row.ReceiptId, row.DraftId, row.DraftVersion }).IsUnique();
            audit.HasOne<ReceiptDraft>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.DraftId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_receipt_duplicate_audit_draft");
            audit.HasOne<Receipt>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.CandidateReceiptId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_receipt_duplicate_audit_candidate");
            audit.HasOne<WorkspaceAccess>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, UserId = row.ActorId })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_receipt_duplicate_audit_actor");
        });
        model.Entity<ReceiptAmountAttestationAudit>(audit =>
        {
            audit.ToTable("receipt_amount_attestation_audit", Personal, table =>
            {
                table.HasCheckConstraint("ck_receipt_amount_attestation_audit_version", "draft_version > 0");
                table.HasCheckConstraint("ck_receipt_amount_attestation_audit_decision", "decision IN ('Attested')");
            });
            audit.Property(row => row.Decision).HasConversion<string>().HasMaxLength(24);
            // Every attestation bumps the draft version, so one row per draft version: a replay can never add a second one.
            audit.HasIndex(row => new { row.WorkspaceId, row.ReceiptId, row.DraftId, row.DraftVersion }).IsUnique();
            audit.HasOne<ReceiptDraft>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.DraftId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_receipt_amount_attestation_audit_draft");
            audit.HasOne<ReceiptRevision>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.RevisionId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_receipt_amount_attestation_audit_revision");
            audit.HasOne<WorkspaceAccess>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, UserId = row.ActorId })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_receipt_amount_attestation_audit_actor");
        });
    }
}

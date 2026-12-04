using bBasket.Domain.Pricing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using static bBasket.Infrastructure.Persistence.BasketDbContext;

namespace bBasket.Infrastructure.Persistence;

internal static class ReceiptModel
{
    private const string DraftStates = "'Draft', 'Processing', 'NeedsReview', 'Failed'";

    public static void Configure(ModelBuilder model)
    {
        model.Entity<Receipt>(receipt =>
        {
            receipt.ToTable("receipts", Personal, table =>
            {
                table.HasCheckConstraint("ck_receipts_version", "version > 0");
                table.HasCheckConstraint("ck_receipts_status",
                    """
                    (status = 'Unpublished' AND published_revision_id IS NULL)
                    OR (status = 'Active' AND published_revision_id IS NOT NULL)
                    OR (status = 'Voided' AND working_draft_id IS NULL)
                    """);
            });
            receipt.Property(row => row.Status).HasConversion<string>().HasMaxLength(24);
            receipt.Property(row => row.Version).IsConcurrencyToken();
            receipt.HasAlternateKey(row => new { row.WorkspaceId, row.Id });
            receipt.HasOne<Workspace>().WithMany().HasForeignKey(row => row.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
            receipt.HasOne<ReceiptDraft>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, ReceiptId = row.Id, row.WorkingDraftId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id })
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("fk_receipts_working_draft");
            receipt.HasOne<ReceiptRevision>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, ReceiptId = row.Id, row.PublishedRevisionId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id })
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("fk_receipts_published_revision");
        });

        model.Entity<ReceiptDraft>(draft =>
        {
            draft.ToTable("receipt_drafts", Personal, table =>
            {
                table.HasCheckConstraint("ck_receipt_drafts_version", "version > 0");
                table.HasCheckConstraint("ck_receipt_drafts_status",
                    $"status IN ({DraftStates}, 'Cancelled', 'Published', 'Superseded')");
                table.HasCheckConstraint("ck_receipt_drafts_currency", "currency ~ '^[A-Z]{3}$'");
            });
            draft.Property(row => row.Status).HasConversion<string>().HasMaxLength(24);
            draft.Property(row => row.Version).IsConcurrencyToken();
            draft.Property(row => row.Currency).HasMaxLength(3);
            draft.Property(row => row.DeclaredTotal).HasPrecision(18, 2);
            draft.Property(row => row.TimeZone).HasMaxLength(64);
            draft.HasAlternateKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id });
            draft.HasIndex(row => new { row.WorkspaceId, row.ReceiptId }).IsUnique()
                .HasFilter($"status IN ({DraftStates})").HasDatabaseName("ux_receipt_drafts_one_working");
            draft.HasOne<Receipt>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.Id })
                .OnDelete(DeleteBehavior.Restrict);
            draft.HasOne<ReceiptRevision>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.BasePublishedRevisionId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_receipt_drafts_base_revision");
            draft.HasOne<Store>().WithMany().HasForeignKey(row => row.StoreId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<ReceiptRevision>(revision =>
        {
            revision.ToTable("receipt_revisions", Personal, table =>
            {
                table.HasCheckConstraint("ck_receipt_revisions_number", "revision_number > 0");
                table.HasCheckConstraint("ck_receipt_revisions_previous",
                    """
                    (previous_revision_id IS NOT NULL AND previous_revision_id <> id AND revision_number > 1)
                    OR (previous_revision_id IS NULL AND revision_number = 1)
                    """);
                table.HasCheckConstraint("ck_receipt_revisions_currency", "currency ~ '^[A-Z]{3}$'");
                table.HasCheckConstraint("ck_receipt_revisions_reconciliation",
                    """
                    (reconciliation_status = 'Reconciled' AND computed_due = declared_total)
                    OR (reconciliation_status = 'Discrepancy' AND reason IS NOT NULL AND btrim(reason) <> '')
                    """);
                table.HasCheckConstraint("ck_receipt_revisions_printed_merchant_key",
                    "printed_merchant_key IS NULL OR (printed_merchant_key_version IS NOT NULL AND starts_with(printed_merchant_key, printed_merchant_key_version || ':'))");
                table.HasCheckConstraint("ck_receipt_revisions_printed_merchant_key_version",
                    "printed_merchant_key_version IS NULL OR printed_merchant_key_version ~ '^pmk[1-9][0-9]{0,3}$'");
                // The handle exists exactly when the key does, and is 128 bits in unpadded base64url.
                table.HasCheckConstraint("ck_receipt_revisions_printed_merchant_handle",
                    "(printed_merchant_key IS NULL) = (printed_merchant_handle IS NULL) AND (printed_merchant_handle IS NULL OR printed_merchant_handle ~ '^[A-Za-z0-9_-]{22}$')");
            });
            revision.Property(row => row.ReconciliationStatus).HasConversion<string>().HasMaxLength(24);
            revision.Property(row => row.Currency).HasMaxLength(3);
            revision.Property(row => row.DeclaredTotal).HasPrecision(18, 2);
            revision.Property(row => row.ComputedDue).HasPrecision(18, 2);
            revision.Property(row => row.TimeZone).HasMaxLength(64);
            revision.Property(row => row.PrintedMerchantKey).HasMaxLength(700);
            revision.Property(row => row.PrintedMerchantKeyVersion).HasMaxLength(16);
            revision.Property(row => row.PrintedMerchantHandle).HasMaxLength(22);
            revision.HasAlternateKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id });
            revision.HasIndex(row => new { row.WorkspaceId, row.ReceiptId, row.RevisionNumber }).IsUnique();
            // Spending drill-down of a printed merchant group, per workspace: clients send the opaque handle, never the key.
            revision.HasIndex(row => new { row.WorkspaceId, row.PrintedMerchantHandle }).HasDatabaseName("ix_receipt_revisions_printed_merchant_handle");
            revision.HasOne<Receipt>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.Id })
                .OnDelete(DeleteBehavior.Restrict);
            revision.HasOne<ReceiptRevision>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.PreviousRevisionId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_receipt_revisions_previous");
            revision.HasOne<WorkspaceAccess>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, UserId = row.PublishedByUserId })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_receipt_revisions_actor");
            revision.HasOne<Store>().WithMany().HasForeignKey(row => row.StoreId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<ReceiptLineIdentity>(identity =>
        {
            identity.ToTable("receipt_line_identities", Personal);
            identity.HasAlternateKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id })
                .HasName("ak_line_identities_receipt");
            identity.HasOne<Receipt>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<ReceiptLineVersion>(line =>
        {
            MapSnapshotChild(line, "receipt_line_versions", table =>
            {
                table.HasCheckConstraint("ck_line_versions_sequence", "sequence >= 0");
                table.HasCheckConstraint("ck_line_versions_quantity", "quantity >= 0");
                table.HasCheckConstraint("ck_line_versions_format", "format_id IS NULL OR product_id IS NOT NULL");
                table.HasCheckConstraint("ck_line_versions_amount_association",
                    "amount_association IN ('NotAssessed', 'Verified', 'Unverified', 'Conflict', 'Manual', 'Attested')");
            });
            line.Property(row => row.Kind).HasConversion<string>().HasMaxLength(24);
            // History (rows saved before ADR-36) is NotAssessed and keeps its eligibility (decision D4).
            line.Property(row => row.AmountAssociation).HasConversion<string>().HasMaxLength(24)
                .HasDefaultValue(LineAmountAssociation.NotAssessed);
            line.Property(row => row.QuantitySource).HasConversion<string>().HasMaxLength(24);
            line.Property(row => row.UnitPriceSource).HasConversion<string>().HasMaxLength(24);
            line.Property(row => row.ResolutionSource).HasConversion<string>().HasMaxLength(24);
            line.Property(row => row.Quantity).HasPrecision(18, 6);
            line.Property(row => row.PrintedUnitPrice).HasPrecision(18, 4);
            line.Property(row => row.ComputedUnitPrice).HasPrecision(18, 4);
            line.Property(row => row.PrintedAmount).HasPrecision(18, 2);
            line.Property(row => row.NetAmount).HasPrecision(18, 2);
            line.Property(row => row.VatRate).HasPrecision(7, 4);
            line.Property(row => row.FormatNetQuantity).HasPrecision(18, 6);
            line.Property(row => row.SaleUnit).HasMaxLength(16);
            line.Property(row => row.FormatNetUnit).HasMaxLength(16);
            line.HasIndex(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.Sequence })
                .IsUnique().HasDatabaseName("ux_line_versions_sequence");
            line.HasAlternateKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.LineIdentityId })
                .HasName("ak_line_versions_identity");
            line.HasAlternateKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.LineIdentityId, row.Id })
                .HasName("ak_line_versions_source");
            line.HasAlternateKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.Id })
                .HasName("ak_line_versions_snapshot");
            line.HasOne<ReceiptLineIdentity>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.LineIdentityId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_line_versions_identity");
            line.HasOne<CommercialProduct>().WithMany().HasForeignKey(row => row.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            line.HasOne<ProductFormat>().WithMany().HasForeignKey(row => new { row.ProductId, row.FormatId })
                .HasPrincipalKey(row => new { row.ProductId, row.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<ReceiptLineLineage>(lineage =>
        {
            lineage.ToTable("receipt_line_lineage", Personal, table =>
                table.HasCheckConstraint("ck_line_lineage_distinct",
                    "old_line_identity_id <> new_line_identity_id AND btrim(reason) <> ''"));
            lineage.HasKey(row => new { row.WorkspaceId, row.ReceiptId, row.RevisionId, row.OldLineIdentityId, row.NewLineIdentityId });
            lineage.Property(row => row.Relation).HasConversion<string>().HasMaxLength(24);
            lineage.Property<bool>("IsPublished").HasComputedColumnSql("true", stored: true);
            lineage.HasOne<ReceiptLineIdentity>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.OldLineIdentityId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_line_lineage_origin");
            lineage.HasOne<ReceiptLineVersion>().WithMany()
                .HasForeignKey("WorkspaceId", "ReceiptId", "RevisionId", "IsPublished", "NewLineIdentityId")
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.LineIdentityId })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_line_lineage_destination");
        });
    }

    internal static void MapSnapshotChild<TEntity>(
        EntityTypeBuilder<TEntity> entity, string tableName, Action<TableBuilder<TEntity>> configure)
        where TEntity : class, IReceiptSnapshotChild
    {
        entity.ToTable(tableName, Personal, table =>
        {
            table.HasCheckConstraint($"ck_{tableName}_parent", "(draft_id IS NULL) <> (revision_id IS NULL)");
            configure(table);
        });
        entity.Property(row => row.DraftId)
            .HasComputedColumnSql("CASE WHEN NOT is_published THEN snapshot_id END", stored: true);
        entity.Property(row => row.RevisionId)
            .HasComputedColumnSql("CASE WHEN is_published THEN snapshot_id END", stored: true);
        entity.HasOne<ReceiptDraft>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.DraftId })
            .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName($"fk_{tableName}_draft");
        entity.HasOne<ReceiptRevision>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.RevisionId })
            .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName($"fk_{tableName}_revision");
    }
}

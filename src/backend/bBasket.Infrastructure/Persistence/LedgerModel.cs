using Microsoft.EntityFrameworkCore;
using static bBasket.Infrastructure.Persistence.BasketDbContext;

namespace bBasket.Infrastructure.Persistence;

internal static class LedgerModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<RawPrintedFragment>(fragment =>
        {
            ReceiptModel.MapSnapshotChild(fragment, "raw_printed_fragments", table =>
            {
                table.HasCheckConstraint("ck_fragments_origin",
                    "origin = 'Manual' OR (origin = 'Printed' AND page_index IS NOT NULL)");
                table.HasCheckConstraint("ck_fragments_position",
                    "sequence >= 0 AND (page_index IS NULL OR page_index >= 0) AND (segment_index IS NULL OR segment_index >= 0)");
            });
            fragment.Property(row => row.Origin).HasConversion<string>().HasMaxLength(24);
            fragment.Property(row => row.Kind).HasConversion<string>().HasMaxLength(24);
            fragment.HasAlternateKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.Id })
                .HasName("ak_fragments_snapshot");
            fragment.HasIndex(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.Sequence })
                .IsUnique().HasDatabaseName("ux_fragments_sequence");
        });

        model.Entity<ReceiptEconomicComponent>(component =>
        {
            ReceiptModel.MapSnapshotChild(component, "economic_components", table =>
            {
                table.HasCheckConstraint("ck_economic_components_event", "btrim(event_key) <> ''");
                table.HasCheckConstraint("ck_economic_components_allocation",
                    "source_allocation IS NULL OR (inclusion = 'Counted' AND source_allocation >= 0)");
                table.HasCheckConstraint("ck_economic_components_inclusion",
                    """
                    (inclusion = 'Counted' AND signed_amount IS NOT NULL AND kind <> 'Unknown' AND parent_component_id IS NULL)
                    OR (inclusion = 'IncludedInOther' AND parent_component_id IS NOT NULL AND parent_component_id <> id
                        AND reason IS NOT NULL AND btrim(reason) <> '')
                    OR (inclusion = 'Unknown' AND parent_component_id IS NULL)
                    """);
                table.HasCheckConstraint("ck_economic_components_sign",
                    "kind NOT IN ('Discount', 'Return') OR signed_amount <= 0");
            });
            component.Property(row => row.EventKey).HasMaxLength(160);
            component.Property(row => row.Kind).HasConversion<string>().HasMaxLength(24);
            component.Property(row => row.SignedAmount).HasPrecision(18, 2);
            component.Property(row => row.Inclusion).HasConversion<string>().HasMaxLength(24);
            component.Property(row => row.RequiredParentInclusion).HasConversion<string>().HasMaxLength(24)
                .HasComputedColumnSql("'Counted'::varchar(24)", stored: true);
            component.Property(row => row.Attribution).HasConversion<string>().HasMaxLength(24);
            component.HasAlternateKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.Id })
                .HasName("ak_economic_components_snapshot");
            component.HasIndex(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.EventKey })
                .IsUnique().HasDatabaseName("ux_economic_components_event");
            // The migration references this unique index to require a Counted parent. Inclusion remains editable on drafts.
            component.HasIndex(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.Id, row.Inclusion })
                .IsUnique().HasDatabaseName("ux_economic_components_parent_kind");
            component.HasOne<RawPrintedFragment>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.PrimarySourceFragmentId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_economic_components_fragment");
            component.HasOne<ReceiptLineVersion>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.LineVersionId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_economic_components_line");
            component.HasOne<ReceiptEconomicComponent>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.ParentComponentId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_economic_components_parent");
        });

        model.Entity<EconomicEvidence>(evidence =>
        {
            evidence.ToTable("economic_evidence", Personal, table =>
                table.HasCheckConstraint("ck_economic_evidence_sequence", "sequence >= 0"));
            evidence.HasKey(row => new { row.ComponentId, row.Sequence });
            evidence.HasIndex(row => new { row.ComponentId, row.FragmentId }).IsUnique();
            evidence.HasOne<ReceiptEconomicComponent>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.ComponentId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_economic_evidence_component");
            evidence.HasOne<RawPrintedFragment>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.FragmentId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_economic_evidence_fragment");
        });

        model.Entity<ReceiptPayment>(payment =>
        {
            ReceiptModel.MapSnapshotChild(payment, "receipt_payments", table =>
                table.HasCheckConstraint("ck_receipt_payments_cash", "tendered >= 0 AND change >= 0"));
            payment.Property(row => row.Kind).HasConversion<string>().HasMaxLength(24);
            payment.Property(row => row.AppliedAmount).HasPrecision(18, 2);
            payment.Property(row => row.Tendered).HasPrecision(18, 2);
            payment.Property(row => row.Change).HasPrecision(18, 2);
        });
    }
}

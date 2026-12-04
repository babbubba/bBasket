using Microsoft.EntityFrameworkCore;
using static bBasket.Infrastructure.Persistence.BasketDbContext;

namespace bBasket.Infrastructure.Persistence;

/// <summary>Private proposals and sources (personal schema) plus the global provenance, review and audit tables.</summary>
internal static class ProposalModel
{
    private const string ProposalStatuses = "'Draft', 'Submitted', 'Approved', 'Rejected', 'Conflicting', 'Withdrawn'";
    private const string TargetTypes =
        "'Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias', 'NutritionProfile', 'RetailChain', 'RetailerLegalEntity', 'Store'";

    public static void Configure(ModelBuilder model)
    {
        model.Entity<CatalogProposalBundle>(bundle =>
        {
            bundle.ToTable("catalog_proposal_bundles", Personal, table =>
            {
                table.HasCheckConstraint("ck_catalog_proposal_bundles_status", $"status IN ({ProposalStatuses})");
                table.HasCheckConstraint("ck_catalog_proposal_bundles_version", "version > 0");
                table.HasCheckConstraint("ck_catalog_proposal_bundles_needs", "requires_catalog OR requires_alias OR requires_nutrition");
            });
            bundle.Property(row => row.Status).HasConversion<string>().HasMaxLength(16);
            bundle.Property(row => row.Version).IsConcurrencyToken();
            bundle.Property(row => row.Fingerprint).HasMaxLength(64);
            bundle.Property(row => row.DecisionReason).HasMaxLength(500);
            bundle.HasAlternateKey(row => new { row.WorkspaceId, row.Id }).HasName("ak_catalog_proposal_bundle_workspace");
            bundle.HasOne<Workspace>().WithMany().HasForeignKey(row => row.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            bundle.HasOne<WorkspaceAccess>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, UserId = row.CreatedByUserId })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_catalog_proposal_bundles_creator");
            // The same normalized content cannot be open twice in one workspace (reuse instead).
            bundle.HasIndex(row => new { row.WorkspaceId, row.Fingerprint }).IsUnique()
                .HasFilter("status IN ('Draft', 'Submitted')").HasDatabaseName("ux_catalog_proposal_bundles_open_fingerprint");
            bundle.HasIndex(row => new { row.Status, row.SubmittedAt }).HasDatabaseName("ix_catalog_proposal_bundles_queue");
        });

        model.Entity<CatalogProposal>(proposal =>
        {
            proposal.ToTable("catalog_proposals", Personal, table =>
            {
                table.HasCheckConstraint("ck_catalog_proposals_status", $"status IN ({ProposalStatuses})");
                table.HasCheckConstraint("ck_catalog_proposals_type", $"target_type IN ({TargetTypes})");
                table.HasCheckConstraint("ck_catalog_proposals_key", "btrim(local_key) <> ''");
                table.HasCheckConstraint("ck_catalog_proposals_expected",
                    "expected_global_version IS NULL OR (target_canonical_id IS NOT NULL AND expected_global_version > 0)");
                table.HasCheckConstraint("ck_catalog_proposals_evidence", "(evidence_kind IS NULL) = (evidence_id IS NULL)");
            });
            proposal.Property(row => row.TargetType).HasConversion<string>().HasMaxLength(24);
            proposal.Property(row => row.Status).HasConversion<string>().HasMaxLength(16);
            proposal.Property(row => row.LocalKey).HasMaxLength(64);
            proposal.Property(row => row.Fingerprint).HasMaxLength(64);
            proposal.Property(row => row.PayloadJson).HasColumnType("jsonb");
            proposal.Property(row => row.EvidenceKind).HasMaxLength(24);
            proposal.Property(row => row.Reason).HasMaxLength(500);
            proposal.Property(row => row.DependsOn).HasDefaultValueSql("'{}'::text[]");
            proposal.HasAlternateKey(row => new { row.WorkspaceId, row.Id }).HasName("ak_catalog_proposal_workspace");
            proposal.HasOne<CatalogProposalBundle>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.BundleId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_catalog_proposals_bundle");
            proposal.HasIndex(row => new { row.BundleId, row.LocalKey }).IsUnique().HasDatabaseName("ux_catalog_proposals_key");
            proposal.HasIndex(row => new { row.BundleId, row.Fingerprint }).IsUnique().HasDatabaseName("ux_catalog_proposals_fingerprint");
        });

        model.Entity<CatalogContributionSource>(source =>
        {
            source.ToTable("catalog_contribution_sources", Personal, table =>
            {
                table.HasCheckConstraint("ck_catalog_sources_status", "status IN ('Active', 'Revoked')");
                table.HasCheckConstraint("ck_catalog_sources_type", $"canonical_type IN ({TargetTypes})");
                table.HasCheckConstraint("ck_catalog_sources_version", "canonical_version > 0 AND authorization_version > 0");
                table.HasCheckConstraint("ck_catalog_sources_evidence", "(evidence_kind IS NULL) = (evidence_id IS NULL)");
            });
            source.Property(row => row.CanonicalType).HasConversion<string>().HasMaxLength(24);
            source.Property(row => row.Status).HasConversion<string>().HasMaxLength(16);
            source.Property(row => row.EvidenceKind).HasMaxLength(24);
            // Alias items rest on the Alias authorization, nutrition on the Nutrition one, everything else on the Catalog one.
            source.Property(row => row.RequiredAuthorizationType).HasConversion<string>().HasMaxLength(24)
                .HasComputedColumnSql("CASE canonical_type WHEN 'GlobalReceiptAlias' THEN 'Alias' WHEN 'NutritionProfile' THEN 'Nutrition' ELSE 'Catalog' END::varchar(24)",
                    stored: true);
            source.HasOne<CatalogProposal>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.ProposalId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_catalog_sources_proposal");
            source.HasOne<ContributionAuthorization>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.RequiredAuthorizationType, row.AuthorizationId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.Type, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_catalog_sources_authorization");
            source.HasIndex(row => new { row.WorkspaceId, row.ProposalId }).IsUnique().HasDatabaseName("ux_catalog_sources_proposal");
            source.HasIndex(row => new { row.CanonicalType, row.CanonicalId, row.Status }).HasDatabaseName("ix_catalog_sources_canonical");
            source.HasIndex(row => new { row.WorkspaceId, row.Status }).HasDatabaseName("ix_catalog_sources_workspace_status");
        });

        model.Entity<PrivateAliasOverride>().HasOne<CatalogProposal>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.ProposalId })
            .HasPrincipalKey(row => new { row.WorkspaceId, row.Id })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_private_alias_overrides_proposal");

        model.Entity<ReceiptLineVersion>().HasOne<CatalogProposal>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.ProposalId })
            .HasPrincipalKey(row => new { row.WorkspaceId, row.Id })
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_line_versions_proposal");
        model.Entity<ReceiptLineVersion>().HasIndex(row => new { row.WorkspaceId, row.ProposalId })
            .HasFilter("proposal_id IS NOT NULL").HasDatabaseName("ix_line_versions_proposal");

        model.Entity<CatalogLinkEvent>(link =>
        {
            link.ToTable("catalog_link_events", Personal, table =>
            {
                table.HasCheckConstraint("ck_catalog_link_events_action", "action IN ('Linked', 'Unlinked', 'AutoLinked', 'Relinked')");
                table.HasCheckConstraint("ck_catalog_link_events_reason", "btrim(reason) <> ''");
            });
            link.Property(row => row.Action).HasConversion<string>().HasMaxLength(16);
            link.Property(row => row.Reason).HasMaxLength(200);
            link.HasOne<Receipt>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_catalog_link_events_receipt");
            link.HasIndex(row => new { row.WorkspaceId, row.ReceiptId, row.CreatedAt }).HasDatabaseName("ix_catalog_link_events_receipt");
            link.HasIndex(row => new { row.WorkspaceId, row.BundleId, row.SnapshotId, row.Action })
                .HasDatabaseName("ix_catalog_link_events_bundle");
        });

        model.Entity<CatalogRecordMeta>(meta =>
        {
            meta.ToTable("record_meta", Catalog, table =>
            {
                table.HasCheckConstraint("ck_record_meta_type", $"entity_type IN ({TargetTypes})");
                table.HasCheckConstraint("ck_record_meta_origin", "origin IN ('Curator', 'Contribution')");
                table.HasCheckConstraint("ck_record_meta_version", "version > 0");
            });
            meta.HasKey(row => new { row.EntityType, row.EntityId });
            meta.Property(row => row.EntityType).HasConversion<string>().HasMaxLength(24);
            meta.Property(row => row.Origin).HasConversion<string>().HasMaxLength(16);
        });

        model.Entity<CatalogReviewItem>(item =>
        {
            item.ToTable("review_items", Catalog, table =>
            {
                table.HasCheckConstraint("ck_review_items_type", $"entity_type IN ({TargetTypes})");
                table.HasCheckConstraint("ck_review_items_status", "status IN ('Open', 'Resolved')");
            });
            item.Property(row => row.EntityType).HasConversion<string>().HasMaxLength(24);
            item.Property(row => row.Status).HasConversion<string>().HasMaxLength(16);
            item.Property(row => row.Reason).HasMaxLength(64);
            item.Property(row => row.Resolution).HasMaxLength(32);
            item.HasIndex(row => new { row.EntityType, row.EntityId }).IsUnique().HasFilter("status = 'Open'")
                .HasDatabaseName("ux_review_items_open_entity");
        });

        model.Entity<CatalogAuditEvent>(audit =>
        {
            audit.ToTable("audit_events", Catalog);
            audit.Property(row => row.EntityType).HasMaxLength(48);
            audit.Property(row => row.Action).HasMaxLength(48);
            audit.Property(row => row.CorrelationId).HasMaxLength(64);
            audit.Property(row => row.DeltaJson).HasColumnType("jsonb");
            audit.HasIndex(row => new { row.EntityType, row.EntityId, row.OccurredAt }).HasDatabaseName("ix_audit_events_entity");
        });

        model.Entity<CatalogOperation>(operation =>
        {
            operation.ToTable("catalog_operations", Personal);
            operation.HasKey(row => new { row.ActorId, row.KeyHash });
            operation.Property(row => row.KeyHash).HasMaxLength(64);
            operation.Property(row => row.Operation).HasMaxLength(200);
            operation.Property(row => row.PayloadHash).HasMaxLength(64);
            operation.Property(row => row.Location).HasMaxLength(400);
            operation.Property(row => row.ETag).HasMaxLength(64);
            operation.HasOne<BasketUser>().WithMany().HasForeignKey(row => row.ActorId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

using Microsoft.EntityFrameworkCore;
using static bBasket.Infrastructure.Persistence.BasketDbContext;

namespace bBasket.Infrastructure.Persistence;

internal static class ContributionModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<ContributionAuthorization>(authorization =>
        {
            authorization.ToTable("contribution_authorizations", Personal, table =>
            {
                table.HasCheckConstraint("ck_contribution_authorizations_type",
                    "type IN ('Price', 'Catalog', 'Alias', 'Nutrition') AND (type <> 'Price' OR scope_id IS NULL)");
                table.HasCheckConstraint("ck_contribution_authorizations_version", "version > 0");
            });
            authorization.Property(row => row.Type).HasConversion<string>().HasMaxLength(24);
            authorization.Property(row => row.IsCurrent).IsConcurrencyToken();
            authorization.HasAlternateKey(row => new { row.WorkspaceId, row.Type, row.Id })
                .HasName("ak_contribution_authorization_workspace");
            authorization.HasIndex(row => new { row.WorkspaceId, row.Type, row.ScopeId, row.Version })
                .IsUnique().AreNullsDistinct(false).HasDatabaseName("ux_contribution_authorization_version");
            authorization.HasIndex(row => new { row.WorkspaceId, row.Type, row.ScopeId })
                .IsUnique().AreNullsDistinct(false).HasFilter("is_current")
                .HasDatabaseName("ux_contribution_authorization_current");
            authorization.HasOne<WorkspaceAccess>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, UserId = row.DecidedByUserId })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_contribution_authorization_actor");
        });

        model.Entity<PriceObservationSource>(source =>
        {
            source.ToTable("price_observation_sources", Personal, table =>
            {
                table.HasCheckConstraint("ck_price_sources_rule", "btrim(rule_version) <> ''");
                table.HasCheckConstraint("ck_price_sources_pending",
                    "status IN ('PendingIdentity', 'PendingAuthorization', 'PendingReview', 'Published', 'Ineligible', 'Withdrawn')");
                // A published source always has its observation and the authorization it was published under.
                table.HasCheckConstraint("ck_price_sources_published",
                    "status <> 'Published' OR (observation_id IS NOT NULL AND authorization_id IS NOT NULL)");
            });
            source.Property(row => row.Status).HasConversion<string>().HasMaxLength(24);
            source.Property(row => row.RuleVersion).HasMaxLength(64);
            source.Property(row => row.IsPublishedRevision).HasComputedColumnSql("true", stored: true);
            source.Property(row => row.RequiredAuthorizationType).HasConversion<string>().HasMaxLength(24)
                .HasComputedColumnSql("'Price'::varchar(24)", stored: true);
            source.HasIndex(row => new { row.WorkspaceId, row.RevisionId, row.LineIdentityId, row.RuleVersion })
                .IsUnique().HasDatabaseName("ux_price_sources_snapshot_rule");
            // At most one Published source per receipt line identity; one observation per source.
            source.HasIndex(row => new { row.WorkspaceId, row.ReceiptId, row.LineIdentityId })
                .IsUnique().HasFilter("status = 'Published'").HasDatabaseName("ux_price_sources_published_line");
            source.HasIndex(row => row.ObservationId).IsUnique().HasFilter("observation_id IS NOT NULL")
                .HasDatabaseName("ux_price_sources_observation");
            source.HasIndex(row => new { row.WorkspaceId, row.Status }).HasDatabaseName("ix_price_sources_workspace_status");
            source.HasIndex(row => row.LineVersionId).HasDatabaseName("ix_price_sources_line_version");
            source.HasOne<PriceObservation>().WithMany().HasForeignKey(row => row.ObservationId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_price_sources_observation");
            source.HasOne<ReceiptLineVersion>().WithMany()
                .HasForeignKey(row => new
                {
                    row.WorkspaceId,
                    row.ReceiptId,
                    row.RevisionId,
                    row.IsPublishedRevision,
                    row.LineIdentityId,
                    row.LineVersionId
                })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.SnapshotId, row.IsPublished, row.LineIdentityId, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_price_sources_line_revision");
            source.HasOne<ContributionAuthorization>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.RequiredAuthorizationType, row.AuthorizationId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.Type, row.Id })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_price_sources_authorization");
        });
    }
}

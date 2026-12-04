using bBasket.Api.Market;
using bBasket.Api.Security;
using bBasket.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

internal sealed class SourceRow
{
    public Guid Id { get; set; }
    public string CanonicalType { get; set; } = "";
    public Guid CanonicalId { get; set; }
}

/// <summary>
/// Effect of revoking a Catalog, Alias or Nutrition authorization, in the same transaction as the revocation itself:
/// the workspace's submitted bundles go back to Draft, its sources become Revoked, and every global record whose only
/// authorized source was one of them (and that is not curator-originated) leaves Verified (Conflicting, reason
/// SourceRevoked), is audited and queued for curator review. This holds for every contributed record, retailer records included
/// (chain, legal entity, store: suspended records leave lookups, resolution and new links until a curator reinstates them; a store
/// or chain change re-evaluates the prices observed there). Identities and historical snapshots are never deleted.
/// Lock order (shared with approval): authorization row, then bundle, then sources, then global records.
/// </summary>
internal sealed class CatalogRevocation(BasketDbContext db, RequestActor actor, IHttpContextAccessor http, PriceProjection prices, TimeProvider clock)
{
    public const string SourceRevokedReason = "SourceRevoked";

    public async Task ApplyAsync(Guid workspaceId, ContributionType type, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var typeName = type.ToString();

        // 1. Pending submissions can no longer be published: back to Draft (the owner can resubmit once authorized again).
        await db.Database.ExecuteSqlAsync($"""
            UPDATE personal.catalog_proposals AS p SET status = 'Draft', updated_at = {now}
            FROM personal.catalog_proposal_bundles AS b
            WHERE b.id = p.bundle_id AND b.workspace_id = {workspaceId} AND b.status = 'Submitted'
            AND (({typeName} = 'Catalog' AND b.requires_catalog) OR ({typeName} = 'Alias' AND b.requires_alias)
                 OR ({typeName} = 'Nutrition' AND b.requires_nutrition))
            """, ct);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE personal.catalog_proposal_bundles AS b SET status = 'Draft', version = version + 1, submitted_at = NULL,
                submitted_by_user_id = NULL, catalog_authorization_id = NULL, catalog_authorization_version = NULL,
                alias_authorization_id = NULL, alias_authorization_version = NULL,
                nutrition_authorization_id = NULL, nutrition_authorization_version = NULL
            WHERE b.workspace_id = {workspaceId} AND b.status = 'Submitted'
            AND (({typeName} = 'Catalog' AND b.requires_catalog) OR ({typeName} = 'Alias' AND b.requires_alias)
                 OR ({typeName} = 'Nutrition' AND b.requires_nutrition))
            """, ct);

        // 2. The workspace's sources of this type stop being publishable.
        var sources = await db.Database.SqlQuery<SourceRow>($"""
            SELECT id AS "Id", canonical_type AS "CanonicalType", canonical_id AS "CanonicalId"
            FROM personal.catalog_contribution_sources
            WHERE workspace_id = {workspaceId} AND required_authorization_type = {typeName} AND status = 'Active'
            FOR UPDATE
            """).ToListAsync(ct);
        if (sources.Count == 0) return;
        var ids = sources.Select(row => row.Id).ToArray();
        await db.Database.ExecuteSqlAsync($"""
            UPDATE personal.catalog_contribution_sources SET status = 'Revoked', revoked_at = {now} WHERE id = ANY({ids})
            """, ct);

        // 3. Records left without an independent authorized source are suspended for curator review.
        foreach (var record in sources.Select(row => (Type: Enum.Parse<ProposalTargetType>(row.CanonicalType), row.CanonicalId)).Distinct())
        {
            if (await CatalogRecordSql.LockAsync(db, record.Type, record.CanonicalId, exclusive: true, ct) != CatalogStatus.Verified) continue;
            var origin = await db.Database.SqlQuery<string>($"""
                SELECT origin AS "Value" FROM catalog.record_meta
                WHERE entity_type = {record.Type.ToString()} AND entity_id = {record.CanonicalId} FOR UPDATE
                """).SingleOrDefaultAsync(ct);
            if (origin != nameof(CatalogOrigin.Contribution)) continue;
            var independent = await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM personal.catalog_contribution_sources
                    WHERE canonical_type = {record.Type.ToString()} AND canonical_id = {record.CanonicalId} AND status = 'Active') AS "Value"
                """).SingleAsync(ct);
            if (independent) continue;

            await CatalogRecordSql.SetStatusAsync(db, record.Type, record.CanonicalId, CatalogStatus.Verified, CatalogStatus.Conflicting, ct);
            await CatalogRecordSql.BumpVersionAsync(db, record.Type, record.CanonicalId, null, ct);
            // Prices derived from the suspended identity (product, format, store or chain) are withdrawn until it is verified again.
            await prices.IdentityChangedAsync(record.Type, record.CanonicalId, ct);
            db.CatalogReviewItems.Add(new CatalogReviewItem
            {
                Id = Guid.NewGuid(), EntityType = record.Type, EntityId = record.CanonicalId, Reason = SourceRevokedReason,
                Status = ReviewItemStatus.Open, CreatedAt = now
            });
            CatalogAudit.Record(db, record.Type.ToString(), record.CanonicalId, "SuspendedSourceRevoked", actor.UserId,
                http.HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N"),
                new { reason = SourceRevokedReason, authorization = typeName, status = nameof(CatalogStatus.Conflicting) });
        }
    }
}

using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

/// <summary>
/// Row-level helpers shared by approval, revocation and review. Table names come from a fixed switch (never from input);
/// every id is a parameter. Locks are held until the surrounding transaction ends.
/// </summary>
#pragma warning disable EF1002 // Table names come from the fixed switch below, never from input; every value is a parameter.
internal static class CatalogRecordSql
{
    public static string Table(ProposalTargetType type) => type switch
    {
        ProposalTargetType.Brand => "catalog.brands",
        ProposalTargetType.MerchandiseProduct => "catalog.merchandise_products",
        ProposalTargetType.CommercialProduct => "catalog.commercial_products",
        ProposalTargetType.ProductFormat => "catalog.product_formats",
        ProposalTargetType.ProductIdentifier => "catalog.product_identifiers",
        ProposalTargetType.GlobalReceiptAlias => "catalog.global_receipt_aliases",
        ProposalTargetType.NutritionProfile => "catalog.nutrition_profiles",
        ProposalTargetType.RetailChain => "catalog.retail_chains",
        ProposalTargetType.RetailerLegalEntity => "catalog.retailer_legal_entities",
        ProposalTargetType.Store => "catalog.stores",
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    /// <summary>
    /// SQL expression of the record status. Chains and legal entities have no status column: a published row is always Verified;
    /// a store is Verified when flagged so (the retailer curator flow only ever writes verified stores).
    /// </summary>
    private static string StatusColumn(ProposalTargetType type) => type switch
    {
        ProposalTargetType.RetailChain or ProposalTargetType.RetailerLegalEntity => "'Verified'",
        ProposalTargetType.Store => "CASE WHEN is_verified THEN 'Verified' ELSE 'Proposed' END",
        _ => "status"
    };

    /// <summary>True for the retailer records, which are curator-vouched at approval and never suspended by a revocation.</summary>
    public static bool IsRetailer(ProposalTargetType type)
        => type is ProposalTargetType.RetailChain or ProposalTargetType.RetailerLegalEntity or ProposalTargetType.Store;

    /// <summary>Locks the record row (FOR SHARE to keep it, FOR UPDATE to change it) and returns its status, or null.</summary>
    public static async Task<CatalogStatus?> LockAsync(BasketDbContext db, ProposalTargetType type, Guid id, bool exclusive,
        CancellationToken ct)
    {
        var mode = exclusive ? "UPDATE" : "SHARE";
        var status = await db.Database.SqlQueryRaw<string>(
            $"SELECT {StatusColumn(type)} AS \"Value\" FROM {Table(type)} WHERE id = {{0}} FOR {mode}", id).SingleOrDefaultAsync(ct);
        return status is null ? null : Enum.Parse<CatalogStatus>(status);
    }

    /// <summary>Changes the status of a locked record (aliases also bump their optimistic version).</summary>
    public static async Task SetStatusAsync(BasketDbContext db, ProposalTargetType type, Guid id, CatalogStatus from, CatalogStatus to,
        CancellationToken ct)
    {
        var bump = type == ProposalTargetType.GlobalReceiptAlias ? ", version = version + 1" : "";
        await db.Database.ExecuteSqlRawAsync($"UPDATE {Table(type)} SET status = {{0}}{bump} WHERE id = {{1}} AND status = {{2}}",
            [to.ToString(), id, from.ToString()], ct);
    }

    /// <summary>Current status of a record without locking it, or null.</summary>
    public static async Task<string?> StatusAsync(BasketDbContext db, ProposalTargetType type, Guid id, CancellationToken ct)
        => await db.Database.SqlQueryRaw<string>($"SELECT {StatusColumn(type)} AS \"Value\" FROM {Table(type)} WHERE id = {{0}}", id)
            .SingleOrDefaultAsync(ct);

    /// <summary>Global version of a record: its meta row, or 1 when it was never touched since its creation.</summary>
    public static async Task<long> VersionAsync(BasketDbContext db, ProposalTargetType type, Guid id, CancellationToken ct)
        => await db.Database.SqlQuery<long>($"""
            SELECT version AS "Value" FROM catalog.record_meta WHERE entity_type = {type.ToString()} AND entity_id = {id}
            """).SingleOrDefaultAsync(ct) is var version and > 0 ? version : 1;

    /// <summary>Creates the meta row when absent (curator origin, version 1) and bumps the version otherwise.</summary>
    public static Task BumpVersionAsync(BasketDbContext db, ProposalTargetType type, Guid id, CatalogOrigin? origin, CancellationToken ct)
        => db.Database.ExecuteSqlAsync($"""
            INSERT INTO catalog.record_meta (entity_type, entity_id, origin, version, updated_at)
            VALUES ({type.ToString()}, {id}, {(origin ?? CatalogOrigin.Curator).ToString()}, 2, {DateTimeOffset.UtcNow})
            ON CONFLICT (entity_type, entity_id) DO UPDATE SET version = catalog.record_meta.version + 1,
                updated_at = EXCLUDED.updated_at,
                origin = COALESCE({origin?.ToString()}, catalog.record_meta.origin)
            """, ct);
}

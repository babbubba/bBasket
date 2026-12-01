using bBasket.Api.Security;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace bBasket.Api.Catalog;

/// <summary>
/// Single write path for global catalog records: one transaction that rechecks the live CatalogCurator grant and
/// security stamp (held with FOR SHARE until commit, so a revocation cannot race the write) and maps database
/// constraint violations to stable problem codes.
/// </summary>
internal sealed class CatalogWriter(BasketDbContext db, RequestActor actor)
{
    public Task WriteAsync(Action add, CancellationToken ct) => WriteAsync(() => { add(); return Task.CompletedTask; }, ct);

    public async Task WriteAsync(Func<Task> work, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var authorized = await db.Database.SqlQuery<bool>($"""
            SELECT true AS "Value" FROM personal.account_grants AS g
            JOIN personal.asp_net_users AS u ON u.id = g.user_id
            WHERE g.user_id = {actor.UserId} AND u.security_stamp = {actor.SecurityStamp}
            AND g.capability = 'CatalogCurator' AND u.is_active AND g.is_active
            FOR SHARE OF g, u
            """).SingleOrDefaultAsync(ct);
        if (!authorized) throw new CatalogApiException(403, "forbidden");
        await work();
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException postgres)
        {
            throw postgres.SqlState switch
            {
                PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ExclusionViolation
                    => new CatalogApiException(409, "catalog_conflict"),
                PostgresErrorCodes.ForeignKeyViolation => new CatalogApiException(422, "unknown_catalog_reference"),
                PostgresErrorCodes.CheckViolation or PostgresErrorCodes.IntegrityConstraintViolation
                    => new CatalogApiException(422, "invalid_catalog_record"),
                _ => exception
            };
        }
        await transaction.CommitAsync(ct);
    }

    /// <summary>Serializes writers that validate a cross-row invariant (for example the category tree).</summary>
    public Task LockAsync(string key, CancellationToken ct)
        => db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
}

using bBasket.Api.Security;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace bBasket.Api.Catalog;

/// <summary>
/// Single write path for global catalog records: one transaction that rechecks the live CatalogCurator grant and
/// security stamp (held with FOR SHARE until commit, so a revocation cannot race the write), audits the global changes
/// and maps database constraint violations to stable problem codes. Inside an Idempotency-Key request the ambient
/// transaction is reused (and committed by the idempotency filter together with the stored result).
/// </summary>
internal sealed class CatalogWriter(BasketDbContext db, RequestActor actor, IHttpContextAccessor http)
{
    /// <summary>Origin recorded in the audit delta of created records (curator, approval...).</summary>
    public string AuditSource { get; set; } = "curator";

    public string CorrelationId => http.HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N");

    public Task WriteAsync(Action add, CancellationToken ct) => WriteAsync(() => { add(); return Task.CompletedTask; }, ct);

    public async Task WriteAsync(Func<Task> work, CancellationToken ct)
        => await WriteAsync<object?>(async () => { await work(); return null; }, ct);

    public async Task<T> WriteAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        await using var own = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await RequireCuratorAsync(ct);
        var result = await work();
        await SaveAsync(ct);
        if (own is not null) await own.CommitAsync(ct);
        return result;
    }

    /// <summary>Locks the live curator grant and security stamp (FOR SHARE) until the transaction ends.</summary>
    public async Task RequireCuratorAsync(CancellationToken ct)
    {
        var authorized = await db.Database.SqlQuery<bool>($"""
            SELECT true AS "Value" FROM personal.account_grants AS g
            JOIN personal.asp_net_users AS u ON u.id = g.user_id
            WHERE g.user_id = {actor.UserId} AND u.security_stamp = {actor.SecurityStamp}
            AND g.capability = 'CatalogCurator' AND u.is_active AND g.is_active
            FOR SHARE OF g, u
            """).SingleOrDefaultAsync(ct);
        if (!authorized) throw new CatalogApiException(403, "forbidden");
    }

    /// <summary>Audits the pending global changes, saves, and maps constraint violations.</summary>
    public async Task SaveAsync(CancellationToken ct)
    {
        CatalogAudit.Capture(db, actor.UserId, CorrelationId, AuditSource);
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
    }

    /// <summary>Serializes writers that validate a cross-row invariant (for example the category tree).</summary>
    public Task LockAsync(string key, CancellationToken ct)
        => db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
}

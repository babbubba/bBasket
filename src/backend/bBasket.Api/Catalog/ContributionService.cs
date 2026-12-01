using bBasket.Api.Market;
using bBasket.Api.Security;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace bBasket.Api.Catalog;

/// <summary>
/// Write path of workspace-private catalog records: one transaction (the ambient one inside an Idempotency-Key request)
/// that locks the caller's active workspace authorization FOR SHARE until commit, then saves with constraint mapping.
/// </summary>
internal sealed class PrivateWriter(BasketDbContext db, RequestActor actor)
{
    public Guid Workspace => actor.WorkspaceId ?? throw new CatalogApiException(403, "forbidden");

    public async Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        await using var own = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        if (!await WorkspaceWriteGuard.IsActiveAsync(db, Workspace, actor.UserId, actor.SecurityStamp, ct))
            throw new CatalogApiException(403, "forbidden");
        var result = await work();
        await SaveAsync(ct);
        if (own is not null) await own.CommitAsync(ct);
        return result;
    }

    public async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException postgres)
        {
            throw postgres.SqlState switch
            {
                PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ExclusionViolation
                    => new CatalogApiException(409, "proposal_conflict"),
                PostgresErrorCodes.ForeignKeyViolation => new CatalogApiException(422, "unknown_catalog_reference"),
                PostgresErrorCodes.CheckViolation or PostgresErrorCodes.IntegrityConstraintViolation
                    => new CatalogApiException(422, "invalid_proposal"),
                _ => exception
            };
        }
    }
}

internal sealed class AuthorizationRow
{
    public Guid Id { get; set; }
    public string Type { get; set; } = "";
    public long Version { get; set; }
    public bool IsAuthorized { get; set; }
}

/// <summary>
/// Per-type contribution authorization of the caller's workspace. Default is not authorized. Every decision is a new
/// version (the previous row stops being current), with actor, time and reason; repeating the current state is a no-op.
/// Revoking Catalog or Alias applies <see cref="CatalogRevocation"/> in the same transaction.
/// </summary>
internal sealed class ContributionService(BasketDbContext db, PrivateWriter writer, RequestActor actor, CatalogRevocation revocation,
    PriceProjection prices, TimeProvider clock)
{
    public async Task<ContributionView[]> ListAsync(CancellationToken ct)
    {
        var rows = await db.ContributionAuthorizations.AsNoTracking().Where(row => row.IsCurrent && row.ScopeId == null).ToArrayAsync(ct);
        return Enum.GetValues<ContributionType>().Select(type => rows.SingleOrDefault(row => row.Type == type) is { } row
            ? ToView(row) : new ContributionView(type.ToString(), false, 0, null, null)).ToArray();
    }

    public async Task<ContributionSourceView[]> ListSourcesAsync(CancellationToken ct)
        => (await db.CatalogContributionSources.AsNoTracking().OrderBy(row => row.CreatedAt).ThenBy(row => row.Id).Take(200).ToArrayAsync(ct))
            .Select(row => new ContributionSourceView(row.ProposalId, row.BundleId, row.CanonicalType.ToString(), row.CanonicalId,
                row.CanonicalVersion, row.Status.ToString(), row.IsReuse, row.AuthorizationVersion)).ToArray();

    public async Task<ContributionView> DecideAsync(string? typeName, ContributionDecisionInput input, CancellationToken ct)
    {
        if (!Enum.TryParse<ContributionType>(typeName, false, out var type) || !Enum.IsDefined(type))
            throw new CatalogApiException(404, "not_found");
        if (input.Authorized is not { } authorized) throw new CatalogApiException(422, "authorization_decision_required");
        var reason = RetailerText.Optional(input.Reason, 500);
        return await writer.RunAsync(async () =>
        {
            var workspace = writer.Workspace;
            var name = type.ToString();
            if (type == ContributionType.Price || !authorized && type is ContributionType.Catalog or ContributionType.Alias)
                await prices.LockCatalogGateAsync(exclusive: type != ContributionType.Price, ct);
            // Serializes decisions of the same type (also the very first one, when there is no row to lock yet).
            var lockKey = type == ContributionType.Price ? PriceProjection.AuthorizationLockKey(workspace) : $"authorization:{workspace:N}:{name}";
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 19))", ct);
            var current = await db.Database.SqlQuery<AuthorizationRow>($"""
                SELECT id AS "Id", type AS "Type", version AS "Version", is_authorized AS "IsAuthorized"
                FROM personal.contribution_authorizations
                WHERE workspace_id = {workspace} AND type = {name} AND scope_id IS NULL AND is_current FOR UPDATE
                """).SingleOrDefaultAsync(ct);
            if (input.ExpectedVersion is { } expected && expected != (current?.Version ?? 0))
                throw new CatalogApiException(412, "stale_version");
            if (current is not null && current.IsAuthorized == authorized)
            {
                // Repeating a grant is a safe retry of the idempotent backfill (nothing changes when already projected).
                if (authorized && type == ContributionType.Price) await prices.AuthorizationChangedAsync(workspace, true, ct);
                return ToView(await db.ContributionAuthorizations.AsNoTracking().SingleAsync(row => row.Id == current.Id, ct));
            }
            if (current is null && !authorized) return new ContributionView(name, false, 0, null, null);

            if (current is not null)
                await db.Database.ExecuteSqlAsync($"UPDATE personal.contribution_authorizations SET is_current = false WHERE id = {current.Id}", ct);
            var decision = new ContributionAuthorization
            {
                Id = Guid.NewGuid(), WorkspaceId = workspace, Type = type, Version = (current?.Version ?? 0) + 1, IsCurrent = true,
                IsAuthorized = authorized, DecidedByUserId = actor.UserId, DecidedAt = clock.GetUtcNow(), Reason = reason
            };
            db.ContributionAuthorizations.Add(decision);
            await writer.SaveAsync(ct);
            if (!authorized && type is ContributionType.Catalog or ContributionType.Alias or ContributionType.Nutrition)
                await revocation.ApplyAsync(workspace, type, ct);
            // Price: the observations of this workspace are withdrawn (revoke) or published (grant) in this very transaction,
            // while the authorization row is still locked FOR UPDATE.
            if (type == ContributionType.Price) await prices.AuthorizationChangedAsync(workspace, authorized, ct);
            return ToView(decision);
        }, ct);
    }

    private static ContributionView ToView(ContributionAuthorization row)
        => new(row.Type.ToString(), row.IsAuthorized, row.Version, row.DecidedAt, row.Reason);
}

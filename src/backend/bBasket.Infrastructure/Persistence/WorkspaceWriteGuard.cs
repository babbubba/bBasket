using Microsoft.EntityFrameworkCore;

namespace bBasket.Infrastructure.Persistence;

public static class WorkspaceWriteGuard
{
    public static Task<bool> IsActiveAsync(BasketDbContext db, Guid workspaceId, Guid actorId, string? securityStamp,
        CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("A transaction is required to lock the workspace authorization.");
        }

        // Serialize writes with revocation by retaining these locks until commit.
        return db.Database.SqlQuery<bool>($"""
            SELECT true AS "Value" FROM personal.asp_net_users AS u
            JOIN personal.workspace_accesses AS a ON a.user_id = u.id
            JOIN personal.workspaces AS w ON w.id = a.workspace_id
            WHERE u.id = {actorId} AND w.id = {workspaceId} AND u.security_stamp = {securityStamp}
            AND u.is_active AND a.is_active AND w.is_active FOR SHARE OF u, a, w
            """).SingleOrDefaultAsync(cancellationToken);
    }
}

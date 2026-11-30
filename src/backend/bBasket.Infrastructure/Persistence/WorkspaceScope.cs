namespace bBasket.Infrastructure.Persistence;

public interface IWorkspaceOwned
{
    Guid WorkspaceId { get; }
}

public sealed class WorkspaceScope
{
    public Guid? WorkspaceId { get; private set; }

    public void Bind(Guid workspaceId)
    {
        if (workspaceId == Guid.Empty || (WorkspaceId.HasValue && WorkspaceId != workspaceId))
        {
            throw new InvalidOperationException("The persistence scope cannot switch workspaces.");
        }

        WorkspaceId = workspaceId;
    }
}

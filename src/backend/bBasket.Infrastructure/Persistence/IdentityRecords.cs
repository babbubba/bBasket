using Microsoft.AspNetCore.Identity;

namespace bBasket.Infrastructure.Persistence;

public sealed class BasketUser : IdentityUser<Guid>
{
    public bool IsActive { get; set; } = true;
}

public sealed class Workspace
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class WorkspaceAccess
{
    public Guid WorkspaceId { get; set; }
    public Guid UserId { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class AccountGrant
{
    public Guid UserId { get; set; }
    public AccountCapability Capability { get; set; }
    public bool IsActive { get; set; } = true;
}

public enum AccountCapability
{
    CatalogCurator,
    AiConfigurationAdmin,
    ConfirmReceiptDiscrepancy
}

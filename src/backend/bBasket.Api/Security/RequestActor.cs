using bBasket.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;

namespace bBasket.Api.Security;

public sealed class RequestActor
{
    public Guid UserId { get; private set; }
    public Guid? WorkspaceId { get; private set; }
    public IReadOnlyList<AccountCapability> Capabilities { get; private set; } = [];
    internal string? SecurityStamp { get; private set; }

    public bool HasCapability(AccountCapability capability) => Capabilities.Contains(capability);

    internal void Initialize(BasketUser user, Guid? workspaceId, IReadOnlyList<AccountCapability> capabilities)
    {
        UserId = user.Id;
        WorkspaceId = workspaceId;
        Capabilities = capabilities;
        SecurityStamp = user.SecurityStamp;
    }
}

public static class BasketPolicies
{
    public const string Session = "BasketSession";
    public const string Workspace = "BasketWorkspace";
    public const string CatalogRead = "BasketCatalogRead";
    public const string CatalogCurator = "BasketCatalogCurator";
    public const string AiConfigurationAdmin = "BasketAiConfigurationAdmin";
    public const string ConfirmReceiptDiscrepancy = "BasketConfirmReceiptDiscrepancy";

    internal static void Configure(AuthorizationOptions options)
    {
        Add(Session, actor => actor.WorkspaceId.HasValue || actor.Capabilities.Count > 0);
        Add(Workspace, actor => actor.WorkspaceId.HasValue);
        Add(CatalogRead, actor => actor.WorkspaceId.HasValue || actor.HasCapability(AccountCapability.CatalogCurator));
        Add(CatalogCurator, actor => actor.HasCapability(AccountCapability.CatalogCurator));
        Add(AiConfigurationAdmin, actor => actor.HasCapability(AccountCapability.AiConfigurationAdmin));
        Add(ConfirmReceiptDiscrepancy, actor => actor.WorkspaceId.HasValue &&
            actor.HasCapability(AccountCapability.ConfirmReceiptDiscrepancy));

        void Add(string policy, Func<RequestActor, bool> condition)
            => options.AddPolicy(policy, builder => builder.RequireAuthenticatedUser()
                .AddRequirements(new ActorRequirement(condition)));
    }
}

internal sealed record ActorRequirement(Func<RequestActor, bool> Condition) : IAuthorizationRequirement;

internal sealed class ActorAuthorizationHandler(RequestActor actor) : AuthorizationHandler<ActorRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, ActorRequirement requirement)
    {
        if (actor.UserId != Guid.Empty && requirement.Condition(actor))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

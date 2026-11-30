namespace bBasket.Infrastructure.Persistence;

public sealed class ContributionAuthorization : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public ContributionType Type { get; set; }
    public Guid? ScopeId { get; set; }
    public long Version { get; set; } = 1;
    public bool IsCurrent { get; set; } = true;
    public bool IsAuthorized { get; set; }
    public Guid DecidedByUserId { get; set; }
    public DateTimeOffset DecidedAt { get; set; }
    public string? Reason { get; set; }
}

public sealed class PriceObservationSource : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid RevisionId { get; set; }
    public Guid LineIdentityId { get; set; }
    public Guid LineVersionId { get; set; }
    public bool IsPublishedRevision { get; private set; }
    public Guid? AuthorizationId { get; set; }
    public ContributionType RequiredAuthorizationType { get; private set; }
    public required string RuleVersion { get; set; }
    public PriceSourceStatus Status { get; set; }
    public string? Reason { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public enum ContributionType { Price, Catalog, Alias, Nutrition }
public enum PriceSourceStatus { PendingIdentity, PendingAuthorization, PendingReview, Ineligible, Withdrawn }

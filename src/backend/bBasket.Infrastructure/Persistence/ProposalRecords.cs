namespace bBasket.Infrastructure.Persistence;

public enum ProposalStatus { Draft, Submitted, Approved, Rejected, Conflicting, Withdrawn }

/// <summary>The global record a proposal item would create (or reuse). Order matters for dependencies, not for storage.</summary>
public enum ProposalTargetType
{
    Brand, MerchandiseProduct, CommercialProduct, ProductFormat, ProductIdentifier, GlobalReceiptAlias, NutritionProfile,
    RetailChain, RetailerLegalEntity, Store
}

public enum ContributionSourceStatus { Active, Revoked }

/// <summary>Who vouches for a global record: a curator directly, or contributions that need an authorized source.</summary>
public enum CatalogOrigin { Curator, Contribution }

public enum ReviewItemStatus { Open, Resolved }

public enum CatalogLinkAction { Linked, Unlinked, AutoLinked, Relinked }

public static class ProposalTargetTypes
{
    /// <summary>Alias items need the Alias authorization, nutrition profiles the Nutrition one; every other item needs the Catalog one.</summary>
    public static ContributionType RequiredAuthorization(this ProposalTargetType type)
        => type switch
        {
            ProposalTargetType.GlobalReceiptAlias => ContributionType.Alias,
            ProposalTargetType.NutritionProfile => ContributionType.Nutrition,
            _ => ContributionType.Catalog
        };
}

/// <summary>
/// A private group of proposals submitted and decided together. The version is the optimistic concurrency token of
/// every decision; the fingerprint deduplicates the same normalized content inside one workspace.
/// </summary>
public sealed class CatalogProposalBundle : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public ProposalStatus Status { get; set; }
    public long Version { get; set; } = 1;
    public required string Fingerprint { get; set; }
    public bool RequiresCatalog { get; set; }
    public bool RequiresAlias { get; set; }
    public bool RequiresNutrition { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public Guid? SubmittedByUserId { get; set; }
    public Guid? CatalogAuthorizationId { get; set; }
    public long? CatalogAuthorizationVersion { get; set; }
    public Guid? AliasAuthorizationId { get; set; }
    public long? AliasAuthorizationVersion { get; set; }
    public Guid? NutritionAuthorizationId { get; set; }
    public long? NutritionAuthorizationVersion { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    /// <summary>The deciding curator; may belong to another workspace, so there is deliberately no access foreign key.</summary>
    public Guid? DecidedByUserId { get; set; }
    public string? DecisionReason { get; set; }
}

/// <summary>One typed, workspace-private proposal. The payload is normalized JSON; references use bundle-local keys.</summary>
public sealed class CatalogProposal : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid BundleId { get; set; }
    public required string LocalKey { get; set; }
    public ProposalTargetType TargetType { get; set; }
    public required string PayloadJson { get; set; }
    public required string Fingerprint { get; set; }
    public string[] DependsOn { get; set; } = [];
    /// <summary>Existing global record this proposal confirms or corrects, with the version the proposer saw.</summary>
    public Guid? TargetCanonicalId { get; set; }
    public long? ExpectedGlobalVersion { get; set; }
    public ProposalStatus Status { get; set; }
    public Guid? ApprovedCanonicalId { get; set; }
    public long? ApprovedCanonicalVersion { get; set; }
    public bool ApprovedAsReuse { get; set; }
    /// <summary>Private evidence pointer (for example a receipt line identity); never part of a reviewer projection.</summary>
    public string? EvidenceKind { get; set; }
    public Guid? EvidenceId { get; set; }
    public string? Reason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// Private link from an approved proposal to the canonical global record, with the authorization version used.
/// Never exposed in a global DTO; revoking the authorization turns it Revoked.
/// </summary>
public sealed class CatalogContributionSource : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ProposalId { get; set; }
    public Guid BundleId { get; set; }
    public ProposalTargetType CanonicalType { get; set; }
    public Guid CanonicalId { get; set; }
    public long CanonicalVersion { get; set; }
    public ContributionType RequiredAuthorizationType { get; private set; }
    public Guid AuthorizationId { get; set; }
    public long AuthorizationVersion { get; set; }
    public ContributionSourceStatus Status { get; set; }
    public bool IsReuse { get; set; }
    public string? EvidenceKind { get; set; }
    public Guid? EvidenceId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>
/// Private audit of a receipt line's catalog link: a manual (un)link on a draft, the automatic link after an approval, or
/// a relink of a published revision. The actor may be a curator from another workspace, so there is no access FK.
/// </summary>
public sealed class CatalogLinkEvent : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    /// <summary>The draft or published revision the change was made in.</summary>
    public Guid SnapshotId { get; set; }
    public bool IsPublished { get; set; }
    public Guid LineIdentityId { get; set; }
    public Guid? ProposalId { get; set; }
    public Guid? BundleId { get; set; }
    public CatalogLinkAction Action { get; set; }
    public Guid? ProductId { get; set; }
    public Guid? FormatId { get; set; }
    public required string Reason { get; set; }
    public Guid ActorId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Global (no workspace) provenance and state version of a record; absent means curator-made, version 1.</summary>
public sealed class CatalogRecordMeta
{
    public ProposalTargetType EntityType { get; set; }
    public Guid EntityId { get; set; }
    public CatalogOrigin Origin { get; set; }
    public long Version { get; set; } = 1;
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A global record parked for curator review (for example after its only authorized source was revoked).</summary>
public sealed class CatalogReviewItem
{
    public Guid Id { get; set; }
    public ProposalTargetType EntityType { get; set; }
    public Guid EntityId { get; set; }
    public required string Reason { get; set; }
    public ReviewItemStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public string? Resolution { get; set; }
}

/// <summary>Curator-only audit of global catalog changes (not public, no workspace, sanitized delta).</summary>
public sealed class CatalogAuditEvent
{
    public Guid Id { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public required string EntityType { get; set; }
    public Guid EntityId { get; set; }
    public required string Action { get; set; }
    public Guid? ActorId { get; set; }
    public required string CorrelationId { get; set; }
    public required string DeltaJson { get; set; }
}

/// <summary>
/// Durable Idempotency-Key record for catalog writes, keyed by (actor, key): same key and payload replays the stored
/// result, same key with another payload is a conflict.
/// </summary>
public sealed class CatalogOperation
{
    public Guid ActorId { get; set; }
    public required string KeyHash { get; set; }
    public required string Operation { get; set; }
    public required string PayloadHash { get; set; }
    public int StatusCode { get; set; }
    public string? Location { get; set; }
    /// <summary>The ETag header of the stored result (replayed with it), or null.</summary>
    public string? ETag { get; set; }
    public required string ResultJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

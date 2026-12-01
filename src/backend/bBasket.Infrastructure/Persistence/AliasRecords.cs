namespace bBasket.Infrastructure.Persistence;

/// <summary>
/// Global, curated mapping from text printed by a retailer to a product (and optionally a verified format).
/// Scoped to a chain, optionally one store and one printed code, with a validity interval; never owned by a workspace.
/// Collisions are explicit: two Verified aliases for the same scope, text and overlapping validity cannot point to
/// different targets (exclusion constraint), and the resolver reports any remaining ambiguity instead of choosing.
/// </summary>
public sealed class GlobalReceiptAlias
{
    public Guid Id { get; set; }
    public Guid ChainId { get; set; }
    public Guid? StoreId { get; set; }
    public string? PrintedCode { get; set; }
    /// <summary>Sanitized short example of the printed text; never a receipt excerpt with context.</summary>
    public string? RawExample { get; set; }
    public required string NormalizedText { get; set; }
    public required string NormalizerVersion { get; set; }
    public Guid ProductId { get; set; }
    public Guid? FormatId { get; set; }
    public CatalogStatus Status { get; set; }
    public DateOnly ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    public long Version { get; set; } = 1;
}

public enum PrivateAliasStatus { Active = 0, Retired = 1 }

/// <summary>
/// A private correction of one workspace: reused by that workspace only, never visible to others and never a global fact.
/// </summary>
public sealed class PrivateAliasOverride : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ChainId { get; set; }
    public Guid? StoreId { get; set; }
    public string? PrintedCode { get; set; }
    public required string NormalizedText { get; set; }
    public required string NormalizerVersion { get; set; }
    public Guid? ProductId { get; set; }
    public Guid? FormatId { get; set; }
    /// <summary>TODO(T24): foreign key to CatalogProposal once the proposal table exists; no constraint before then.</summary>
    public Guid? ProposalId { get; set; }
    public PrivateAliasStatus Status { get; set; }
    public DateOnly ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RetiredAt { get; set; }
}

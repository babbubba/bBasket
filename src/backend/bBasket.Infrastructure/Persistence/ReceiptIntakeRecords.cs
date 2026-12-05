namespace bBasket.Infrastructure.Persistence;

public sealed class ReceiptOperation : IWorkspaceOwned
{
    public Guid WorkspaceId { get; set; }
    public Guid ActorId { get; set; }
    public required string Operation { get; set; }
    public required string KeyHash { get; set; }
    public required string PayloadHash { get; set; }
    public required string ResultJson { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class ReceiptDuplicateAudit : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid DraftId { get; set; }
    public long DraftVersion { get; set; }
    public Guid CandidateReceiptId { get; set; }
    public Guid ActorId { get; set; }
    public required string Fingerprint { get; set; }
    public ReceiptDuplicateResolution Resolution { get; set; }
    public required string Reason { get; set; }
    public int PagesMerged { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public enum ReceiptDuplicateResolution
{
    KeepBoth,
    MergePages,
    DiscardDuplicate
}

/// <summary>
/// ADR-36 audit of an owner's manual amount confirmation (attestation) of one draft line: who, when, on which draft version, which
/// line, which decision. Ids and states only, never an amount or any receipt text. Append-only: the one allowed change is the
/// single link to the revision that published the attested line (set in the confirming transaction), enforced by a trigger.
/// A draft that is cancelled or superseded keeps its rows with no revision. Same lifetime as the receipt (no TTL, Restrict FKs).
/// </summary>
public sealed class ReceiptAmountAttestationAudit : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid DraftId { get; set; }
    /// <summary>The draft version this attestation produced.</summary>
    public long DraftVersion { get; set; }
    /// <summary>Stable identity of the attested line (not a foreign key: draft lines are rewritten on save).</summary>
    public Guid LineIdentityId { get; set; }
    public Guid ActorId { get; set; }
    public AmountAttestationDecision Decision { get; set; }
    /// <summary>The revision that first published the attested line, set once when its draft is confirmed; null until then.</summary>
    public Guid? RevisionId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Persisted by name. Today the owner can only attest; keep the column a decision so a future withdrawal fits.</summary>
public enum AmountAttestationDecision
{
    Attested
}

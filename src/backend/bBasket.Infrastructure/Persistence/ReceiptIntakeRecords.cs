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

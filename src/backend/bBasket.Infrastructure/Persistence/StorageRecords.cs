namespace bBasket.Infrastructure.Persistence;

public sealed class ReceiptUpload : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ActorId { get; set; }
    public required string IdempotencyKeyHash { get; set; }
    public Guid? ReceiptId { get; set; }
    public Guid? DraftId { get; set; }
    public long? ExpectedDraftVersion { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public long Version { get; set; } = 1;
    public ReceiptUploadStatus Status { get; set; }
}

public enum ReceiptUploadStatus { Open, Cancelled, Expired, Attached }

public sealed class ReceiptUploadPage : IWorkspaceOwned
{
    public Guid WorkspaceId { get; set; }
    public Guid UploadId { get; set; }
    public int PageIndex { get; set; }
    public required ReceiptImageData Data { get; set; }
}

public sealed class ReceiptImage : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid DraftId { get; set; }
    public int PageIndex { get; set; }
    public required ReceiptImageData Data { get; set; }
}

public sealed record ReceiptImageData(Guid OriginalKey, Guid DerivedKey, string Sha256, string DerivedSha256,
    string MimeType, long Bytes, int Width, int Height, int EncodedOrigin, int DerivedWidth, int DerivedHeight);

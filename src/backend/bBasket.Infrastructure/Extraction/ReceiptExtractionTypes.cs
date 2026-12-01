using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Persistence;

namespace bBasket.Infrastructure.Extraction;

public sealed record ReceiptSegmentGeometry(int PageIndex, int SegmentIndex, int PageHeight, int Top, int Height,
    int EncodedOrigin)
{
    public string Id => $"p{PageIndex}-s{SegmentIndex}";
}

public sealed record ReceiptSegmentObservation(ReceiptSegmentGeometry Geometry, AiReceiptExtraction? Value, string? Error);
public sealed record ReceiptExtractionOutput(IReadOnlyList<ReceiptSegmentObservation> Segments, bool Complete);
public sealed record ReceiptSegmentReview(ReceiptSegmentGeometry Geometry, bool Complete, string? Error);
public sealed record ReceiptFieldEvidence(string FieldPath, Guid? FragmentId, int PageIndex, int SegmentIndex,
    string? PrintedText, AiBoundingBox? OriginalBox, string ReadStatus, string? BoxQuality = null);
public sealed record ReceiptReviewDetails(IReadOnlyList<string> Warnings, IReadOnlyList<ReceiptSegmentReview> Segments,
    IReadOnlyList<ReceiptFieldEvidence> Evidence, IReadOnlyList<ReceiptExtractionLineSource>? LineSources = null,
    IReadOnlyList<ReceiptAnomaly>? Anomalies = null, string? MerchantStoreCode = null,
    bBasket.Infrastructure.Resolution.ReceiptResolutionReview? Resolution = null, string? MerchantLegalName = null,
    IReadOnlyList<ReceiptExtractionLineSource>? LineAnnotations = null, IReadOnlyList<string>? ActiveWarnings = null);
public sealed record ReceiptExtractionLineSource(Guid LineIdentityId, Guid LineVersionId, IReadOnlyList<Guid> FragmentIds);

public sealed class ReceiptExtractionSegment : IWorkspaceOwned
{
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid DraftId { get; set; }
    public Guid JobId { get; set; }
    public int PageIndex { get; set; }
    public int SegmentIndex { get; set; }
    public required string ParsedJson { get; set; }
}

public sealed class ReceiptDraftExtraction : IWorkspaceOwned
{
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid DraftId { get; set; }
    public Guid JobId { get; set; }
    public long AppliedDraftVersion { get; set; }
    public bool CoverageComplete { get; set; }
    public required string ReviewJson { get; set; }
}

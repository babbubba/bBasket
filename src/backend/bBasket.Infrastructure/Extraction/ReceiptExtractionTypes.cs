using System.Text.Json.Serialization;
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
/// <summary>
/// OriginalBox: fractions of the stored original (the UI orients it with the EXIF origin); on a page transcribed on its
/// normalized image it is the enclosing rectangle of the box read there (contract C). NormalizedBox/GeometryVersion (GEO-G4b,
/// additive, omitted when null): the exact box as read, in unit coordinates of the page's normalized image (already oriented),
/// and the page geometry version it belongs to; null for pages read on the current derivative and for evidence stored before.
/// </summary>
public sealed record ReceiptFieldEvidence(string FieldPath, Guid? FragmentId, int PageIndex, int SegmentIndex,
    string? PrintedText, AiBoundingBox? OriginalBox, string ReadStatus, string? BoxQuality = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AiBoundingBox? NormalizedBox = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GeometryVersion = null);
public sealed record ReceiptReviewDetails(IReadOnlyList<string> Warnings, IReadOnlyList<ReceiptSegmentReview> Segments,
    IReadOnlyList<ReceiptFieldEvidence> Evidence, IReadOnlyList<ReceiptExtractionLineSource>? LineSources = null,
    IReadOnlyList<ReceiptAnomaly>? Anomalies = null, string? MerchantStoreCode = null,
    bBasket.Infrastructure.Resolution.ReceiptResolutionReview? Resolution = null, string? MerchantLegalName = null,
    IReadOnlyList<ReceiptExtractionLineSource>? LineAnnotations = null, IReadOnlyList<string>? ActiveWarnings = null,
    IReadOnlyList<ReceiptExtractionLineLink>? LineLinks = null);
public sealed record ReceiptExtractionLineSource(Guid LineIdentityId, Guid LineVersionId, IReadOnlyList<Guid> FragmentIds);
/// <summary>
/// Visual link of an article (<paramref name="LineIdentityId"/>) to printed rows that belong to it (GEO-G3, contract B): Kind is
/// <see cref="ReceiptLineLinkRule.Discount"/> or <see cref="ReceiptLineLinkRule.QuantityDetail"/>. LinkedLineIdentityId is the
/// linked draft line when the linked row is one, null when it is printed text only (a discount is a ledger component, not a
/// draft line). Evidence only: it never changes amounts, the ledger or anomalies. Absent (null) = no link.
/// </summary>
public sealed record ReceiptExtractionLineLink(Guid LineIdentityId, Guid? LinkedLineIdentityId, IReadOnlyList<Guid> FragmentIds, string Kind);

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

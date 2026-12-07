namespace bBasket.Api.Receipts;

internal sealed record ReceiptConfirmationInput(Guid? BasePublishedRevisionId, string? Mode, string? Reason,
    string? CoverageAttestation, ReceiptLineageInput[]? Lineage);
internal sealed record ReceiptLineageInput(Guid OldLineIdentityId, Guid NewLineIdentityId, string? Relation, string? Reason);
internal sealed record ReceiptReasonInput(string? Reason);
internal sealed record ReceiptReviewResponse(long DraftVersion, Guid? BasePublishedRevisionId, string Status,
    bool CoverageComplete, bool CanConfirmNormally, bool CanConfirmWithException, bool MayConfirmDiscrepancy,
    string? ComputedDue, string? DeclaredTotalDifference, string? AppliedPaymentTotal, ReceiptIssueView[] Issues);
internal sealed record ReceiptIssueView(string Code, string Severity, Guid? EntityId, string? ExpectedAmount, string? ActualAmount);
internal sealed record ReceiptConfirmedResponse(Guid ReceiptId, long ReceiptVersion, Guid RevisionId, int RevisionNumber,
    string ReconciliationStatus);
internal sealed record ReceiptNextDraftResponse(Guid ReceiptId, long ReceiptVersion, Guid DraftId, long DraftVersion,
    Guid? PublishedRevisionId, Guid? JobId, Guid? PreviousDraftId);
internal sealed record ReceiptLifecycleResponse(Guid ReceiptId, long ReceiptVersion, string Status,
    Guid? PublishedRevisionId, Guid? WorkingDraftId);
internal sealed record ReceiptCollectionResponse(ReceiptListItem[] Items, string? NextCursor);
internal sealed record ReceiptListItem(Guid ReceiptId, long ReceiptVersion, string Status, Guid? PublishedRevisionId,
    Guid? WorkingDraftId, string? MerchantName, DateOnly? PurchaseDate, string? WorkingDraftStatus = null);
internal sealed record ReceiptRevisionSummary(Guid RevisionId, int RevisionNumber, Guid? PreviousRevisionId,
    string ReconciliationStatus, DateTimeOffset PublishedAt, string? Reason);
internal sealed record ReceiptHistoryResponse(Guid ReceiptId, string ReceiptStatus,
    Guid? PublishedRevisionId, ReceiptRevisionSummary[] Items, int? NextBefore);
internal sealed record ReceiptPublishedLine(ReceiptLineView Line, string? NetAmount, string? CalculatedUnitPrice);
internal sealed record ReceiptPaymentView(string Kind, string AppliedAmount, string? Tendered, string? Change);
/// <summary>
/// A published revision. <c>PrintedKey</c> is the opaque handle of the printed merchant key stored on it (null without a printed name; the key itself never leaves the server): the
/// <c>printedGroup</c> of <c>GET /spending/receipts</c> to list the other receipts printed by the same merchant.
/// </summary>
internal sealed record ReceiptRevisionView(Guid ReceiptId, string ReceiptStatus, bool IsCurrent, Guid RevisionId,
    int RevisionNumber, Guid? PreviousRevisionId, string ReconciliationStatus, DateTimeOffset PublishedAt, string? Reason,
    ReceiptHeaderInput Header, string ComputedDue, string DeclaredTotalDifference, ReceiptPublishedLine[] Lines,
    ReceiptImageView[] Images, ReceiptPaymentView[] Payments, ReceiptLineageInput[] Lineage, string? PrintedKey);

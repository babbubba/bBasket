namespace bBasket.Infrastructure.Ai;

internal sealed record AiReceiptWireMerchant(string? ChainName, string? LegalName, string? VatNumber, string? StoreAddress,
    string? StoreCode, IReadOnlyList<string> Evidence);
internal sealed record AiReceiptWireDocument(string? LocalDate, string? LocalTime, string? Timezone, string? Number,
    string? Currency, string? Total, string? TaxTotal, AiReceiptWireDocumentEvidence Evidence);
internal sealed record AiReceiptWireDocumentEvidence(string? LocalDate, string? Total, string? Number = null,
    string? LocalTime = null, string? Currency = null);
/// <summary>Canonical-evidence fields (ADR-36) mirror <see cref="AiReceiptFragment"/>: optional, null = not provided.</summary>
internal sealed record AiReceiptWireFragment(string FragmentId, int PageIndex, string? SegmentId, int Order, string RawText,
    AiBoundingBox? Bbox, string? BoxQuality = null, string? Role = null, IReadOnlyList<string>? Cells = null,
    string? TranscriberText = null, AiBoundingBox? RawBbox = null, AiEvidenceProvenance? Provenance = null,
    IReadOnlyList<AiEvidenceConflict>? Conflicts = null);
/// <summary>AmountAssociation: AiAmountAssociation name of the line's spatial amount check (ADR-36); null = not assessed.</summary>
internal sealed record AiReceiptWireLine(int Sequence, string RawText, string Kind, string? Quantity, string QuantitySource,
    string? SaleUnit, string? UnitPrice, string UnitPriceSource, string? LineAmount, decimal? VatRate,
    string? PrintedProductCode, int PageIndex, IReadOnlyList<string> FragmentIds,
    IReadOnlyList<string>? AnnotationFragmentIds = null, string? AmountAssociation = null);
internal sealed record AiReceiptWireAdjustment(IReadOnlyList<string> FragmentIds, string RawText, int? LineSequence,
    string? Amount, string Kind, string Inclusion, string PromotionKind);
internal sealed record AiReceiptWirePayment(IReadOnlyList<string> FragmentIds, string Method, string? Amount,
    string? Tendered, string? Change, string RawText);
/// <summary>SpatialRule: version of the spatial association rule that assessed the lines (ADR-36); null = not assessed.</summary>
internal sealed record AiReceiptWireExtraction(AiReceiptWireMerchant Merchant, AiReceiptWireDocument Document, AiReceiptCoverage Coverage,
    IReadOnlyList<AiReceiptWireFragment> Fragments, IReadOnlyList<AiReceiptWireLine> Lines, IReadOnlyList<AiReceiptWireAdjustment> Adjustments,
    IReadOnlyList<AiReceiptWirePayment> Payments, IReadOnlyList<string> Warnings, IReadOnlyList<ReceiptAnomaly>? Anomalies = null,
    string? SpatialRule = null);

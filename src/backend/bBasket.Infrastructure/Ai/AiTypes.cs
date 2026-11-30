using System.Text.Json;

namespace bBasket.Infrastructure.Ai;

// ReceiptTranscriber reads printed lines and positions from the photo; ReceiptExtractor interprets them by reference.
public enum AiSpecialist { ReceiptExtractor, ProductResolver, MerchandiseClassifier, NutritionExtractor, ReceiptTranscriber }
public enum AiProviderKind { Fake, Sparky }

public enum AiFailureCode
{
    InvalidInput, Unavailable, Timeout, Cancelled, ContextLimit, InvalidSchema, MalformedOutput,
    UnsupportedCapability, RateLimited, BudgetExceeded, Truncated, ProviderFailure, InvalidOutputReference
}

public sealed record AiFailure(AiFailureCode Code, bool Transient = false, TimeSpan? RetryAfter = null, string? Detail = null);
public sealed record AiImage(ReadOnlyMemory<byte> Bytes, string MimeType);
public sealed record AiInput(string Text, IReadOnlyList<AiImage> Images, IReadOnlySet<string>? AllowedSubjectIds = null,
    IReadOnlySet<string>? AllowedCandidateIds = null)
{
    public override string ToString() => nameof(AiInput);
}

public sealed record AiModelPin(AiSpecialist Specialist, AiProviderKind Provider, string Model,
    string ServerModelId, bool StructuredOutput, string Version);

public sealed record AiRequest(AiModelPin Pin, Guid CorrelationId, string Instructions, JsonElement Schema,
    AiInput Input, int MaxOutputTokens);

public sealed record AiProviderResult(string? Text, AiFailure? Failure, long? InputTokens = null, long? OutputTokens = null)
{
    public static AiProviderResult Failed(AiFailure failure) => new(null, failure);
    public override string ToString() => nameof(AiProviderResult);
}

public interface IAiProvider
{
    Task<AiProviderResult> InvokeAsync(AiRequest request, CancellationToken cancellationToken);
}

public sealed class AiResult<T> where T : class
{
    private AiResult(T? value, AiFailure? failure) { Value = value; Failure = failure; }
    public T? Value { get; }
    public AiFailure? Failure { get; }
    public static AiResult<T> Success(T value) => new(value, null);
    public static AiResult<T> Fail(AiFailure failure) => new(null, failure);
}

public sealed record AiEvidence(string FieldPath, int PageIndex, string? PrintedText, AiBoundingBox? Bbox, string ReadStatus);
public sealed record AiBoundingBox(decimal X, decimal Y, decimal Width, decimal Height);
public sealed record AiReceiptMerchant(string? ChainName, string? LegalName, string? VatNumber, string? StoreAddress,
    string? StoreCode, IReadOnlyList<AiEvidence> Evidence);
public sealed record AiReceiptDocument(string? LocalDate, string? LocalTime, string? Timezone, string? Number,
    string? Currency, string? Total, string? TaxTotal, IReadOnlyList<AiEvidence> Evidence);
public sealed record AiReceiptCoverage(IReadOnlyList<int> Pages, bool Incomplete);
public sealed record AiReceiptFragment(string FragmentId, int PageIndex, string? SegmentId, int Order, string RawText,
    string Kind, AiBoundingBox? Bbox);
public sealed record AiReceiptLine(int Sequence, string RawText, string Kind, string? Quantity, string QuantitySource,
    string? SaleUnit, string? UnitPrice, string UnitPriceSource, string? LineAmount, string? VatRate,
    string? PrintedProductCode, int PageIndex, IReadOnlyList<string> FragmentIds, IReadOnlyList<AiEvidence> Evidence);
public sealed record AiReceiptAdjustment(IReadOnlyList<string> FragmentIds, string RawText, int? LineSequence,
    string? Amount, string Kind, string Inclusion, string PromotionKind, IReadOnlyList<AiEvidence> Evidence);
public sealed record AiReceiptPayment(IReadOnlyList<string> FragmentIds, string Method, string? Amount,
    string? Tendered, string? Change, string RawText, IReadOnlyList<AiEvidence> Evidence);
public sealed record AiReceiptExtraction(AiReceiptMerchant Merchant, AiReceiptDocument Document, AiReceiptCoverage Coverage,
    IReadOnlyList<AiReceiptFragment> Fragments, IReadOnlyList<AiReceiptLine> Lines, IReadOnlyList<AiReceiptAdjustment> Adjustments,
    IReadOnlyList<AiReceiptPayment> Payments, IReadOnlyList<string> Warnings);

/// <summary>Printed lines read by the transcriber, in reading order. A null box means the position is unknown.</summary>
public sealed record AiLayoutLine(string Text, AiBoundingBox? Bbox);
public sealed record AiReceiptLayout(IReadOnlyList<AiLayoutLine> Lines, bool Incomplete);

/// <summary>Interpreter output: roles assigned by ID to printed fragments and printed tokens, never values.</summary>
public sealed record AiReceiptFactRef(string Kind, IReadOnlyList<string> Refs, string? Token);
public sealed record AiReceiptEventRef(string Kind, IReadOnlyList<string> Refs, string? Amount, string? Quantity,
    string? UnitPrice, string? VatRate, string? Method);
public sealed record AiReceiptReferences(IReadOnlyList<AiReceiptFactRef> Facts, IReadOnlyList<AiReceiptEventRef> Events);

public sealed record AiProductDecision(string LineId, string Decision, string? CandidateProductId, string? CandidateFormatId,
    string? ProposedName, string? ProposedBrand, string? ProposedFormat, IReadOnlyList<string> EvidenceRefs, string? Reason,
    string? Uncertainty);
public sealed record AiProductResolution(IReadOnlyList<AiProductDecision> Decisions);
public sealed record AiMerchandiseDecision(string CorrelationId, string Decision, string? MerchandiseProductId,
    string? ProposedCanonicalName, string? CategoryCandidateId, string? Reason);
public sealed record AiMerchandiseClassification(IReadOnlyList<AiMerchandiseDecision> Decisions);
public sealed record AiNutritionValue(string Code, string? Value, string? Bound, string? Unit, string Qualifier,
    string RawText, IReadOnlyList<AiEvidence> Evidence);
public sealed record AiNutritionBasis(string BasisKind, string? BaseQuantity, string? BaseUnit, string? Label,
    IReadOnlyList<AiNutritionValue> Nutrients);
public sealed record AiNutritionExtraction(IReadOnlyList<AiNutritionBasis> Bases, IReadOnlyList<string> Warnings);

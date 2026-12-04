using System.Text.Json;
using System.Text.Json.Serialization;

namespace bBasket.Infrastructure.Ai;

// ReceiptTranscriber reads printed lines and positions from the photo; ReceiptExtractor interprets them by reference.
public enum AiSpecialist { ReceiptExtractor, ProductResolver, MerchandiseClassifier, NutritionExtractor, ReceiptTranscriber }
// Values are persisted by name in configuration revisions: never rename or reorder existing members.
public enum AiProviderKind { Fake, Sparky, OpenRouter }

/// <summary>Monetary state of one metered AI call (OR03). Unknown/Pending are never shown as zero.</summary>
public enum AiCostStatus { Pending, Reported, Reconciled, Unknown, NotApplicable }

/// <summary>
/// Metering data read from the provider envelope BEFORE output validation (OR01 contract). Every field is nullable: a
/// missing value is unknown, never zero. CostUsd is the amount the provider reported as charged (OpenRouter usage.cost),
/// never recomputed from list prices. TotalTokens/ReasoningTokens/CachedTokens are provider details already included in
/// the input/output counts of <see cref="AiProviderResult"/>: never sum them again.
/// </summary>
public sealed record AiUsageMetadata(string? ActualModel = null, string? UpstreamProvider = null,
    string? ExternalGenerationId = null, long? TotalTokens = null, long? ReasoningTokens = null, long? CachedTokens = null,
    long? CacheWriteTokens = null, decimal? CostUsd = null, string? FinishReason = null, string? DataPolicy = null);

/// <summary>
/// Data-retention policy of the OpenRouter provider (ADR-35). Protected (default) = <c>data_collection: "deny"</c> and
/// <c>zdr: true</c>: only zero-data-retention endpoints that do not collect data. Permissive = <c>data_collection: "allow"</c> and
/// <c>zdr: false</c>: endpoints that may retain or use the requests (receipt photos included), chosen explicitly by an administrator.
/// </summary>
public enum AiDataMode { Protected, Permissive }

public static class AiDataModes
{
    public const string ProtectedName = "protected";
    public const string PermissiveName = "permissive";

    /// <summary>Stable lowercase name used in the database, the API and the usage ledger.</summary>
    public static string Name(AiDataMode mode) => mode == AiDataMode.Permissive ? PermissiveName : ProtectedName;

    public static bool TryParse(string? value, out AiDataMode mode)
    {
        mode = AiDataMode.Protected;
        switch (value)
        {
            case ProtectedName: return true;
            case PermissiveName: mode = AiDataMode.Permissive; return true;
            default: return false;
        }
    }

    /// <summary>The <c>provider.data_collection</c> value sent to OpenRouter for the mode.</summary>
    public static string DataCollection(AiDataMode mode) => mode == AiDataMode.Permissive ? "allow" : "deny";

    /// <summary>The <c>provider.zdr</c> value sent to OpenRouter for the mode.</summary>
    public static bool Zdr(AiDataMode mode) => mode != AiDataMode.Permissive;
}

public enum AiFailureCode
{
    InvalidInput, Unavailable, Timeout, Cancelled, ContextLimit, InvalidSchema, MalformedOutput,
    UnsupportedCapability, RateLimited, BudgetExceeded, Truncated, ProviderFailure, InvalidOutputReference,
    /// <summary>The provider has no endpoint for the model that satisfies the configured data policy (ADR-35: ZDR and no data collection by default, required parameters).</summary>
    NoCompliantEndpoint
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

/// <param name="SettingsVersion">
/// Version of the provider settings the job was pinned with and that the harness verified (ADR-34). The provider compares it with the
/// version of the very connection (URL and key) it is about to use and refuses on a difference, so a change between the check and the
/// call cannot send the job to another endpoint or with another key. Null = no fence (direct calls, fake, probe).
/// </param>
public sealed record AiRequest(AiModelPin Pin, Guid CorrelationId, string Instructions, JsonElement Schema,
    AiInput Input, int MaxOutputTokens, long? SettingsVersion = null);

/// <summary>
/// Provider answer. Usage is kept on failures too (truncation, model mismatch, schema errors): a billed but rejected
/// answer still reaches the usage ledger. Validation outcome stays separate from cost.
/// </summary>
public sealed record AiProviderResult(string? Text, AiFailure? Failure, long? InputTokens = null, long? OutputTokens = null,
    AiUsageMetadata? Usage = null)
{
    public static AiProviderResult Failed(AiFailure failure) => new(null, failure);
    public static AiProviderResult Failed(AiFailure failure, long? inputTokens, long? outputTokens, AiUsageMetadata? usage)
        => new(null, failure, inputTokens, outputTokens, usage);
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
/// <summary>BoxQuality is an AiBoxQuality name; null = unknown (checkpoints written before X2).</summary>
public sealed record AiReceiptFragment(string FragmentId, int PageIndex, string? SegmentId, int Order, string RawText,
    string Kind, AiBoundingBox? Bbox, string? BoxQuality = null);
/// <summary>AnnotationFragmentIds: printed annotation rows (promotion label, offer text) that belong to this line; null in checkpoints written before X2.</summary>
public sealed record AiReceiptLine(int Sequence, string RawText, string Kind, string? Quantity, string QuantitySource,
    string? SaleUnit, string? UnitPrice, string UnitPriceSource, string? LineAmount, string? VatRate,
    string? PrintedProductCode, int PageIndex, IReadOnlyList<string> FragmentIds, IReadOnlyList<AiEvidence> Evidence,
    IReadOnlyList<string>? AnnotationFragmentIds = null);
public sealed record AiReceiptAdjustment(IReadOnlyList<string> FragmentIds, string RawText, int? LineSequence,
    string? Amount, string Kind, string Inclusion, string PromotionKind, IReadOnlyList<AiEvidence> Evidence);
public sealed record AiReceiptPayment(IReadOnlyList<string> FragmentIds, string Method, string? Amount,
    string? Tendered, string? Change, string RawText, IReadOnlyList<AiEvidence> Evidence);
public sealed record AiReceiptExtraction(AiReceiptMerchant Merchant, AiReceiptDocument Document, AiReceiptCoverage Coverage,
    IReadOnlyList<AiReceiptFragment> Fragments, IReadOnlyList<AiReceiptLine> Lines, IReadOnlyList<AiReceiptAdjustment> Adjustments,
    IReadOnlyList<AiReceiptPayment> Payments, IReadOnlyList<string> Warnings, IReadOnlyList<ReceiptAnomaly>? Anomalies = null);

/// <summary>
/// Printed economic content that deterministic validation could not accept. It carries the printed text the model pointed at
/// (or the uncovered printed amount line) so the owner can add or fix the line by hand. RawText is the owner's private
/// receipt content: it is shown only through the owner's draft review and never logged. Code, EventKind and Reason are
/// assembler constants (see ReceiptAnomalyCodes), never model text; FragmentIds are local to PageIndex/SegmentIndex.
/// </summary>
public sealed record ReceiptAnomaly(string Code, string EventKind, string? RawText, string? AmountText, int PageIndex,
    int SegmentIndex, IReadOnlyList<string> FragmentIds, string Reason, Guid? LineIdentityId = null,
    IReadOnlyList<Guid>? SourceFragmentIds = null, string? Status = null);

/// <summary>Review status of an anomaly, computed at every read of the extraction (never stored).</summary>
public static class ReceiptAnomalyStatus
{
    public const string Open = "Open";
    public const string ResolvedManual = "ResolvedManual";
    public const string ResolvedAuto = "ResolvedAuto";
    public const string NeedsVerification = "NeedsVerification";
}

public static class ReceiptAnomalyCodes
{
    public const string DroppedEvent = "DroppedEvent";
    public const string DroppedField = "DroppedField";
    public const string UncoveredAmount = "UncoveredAmount";
    public const string BudgetExhaustedSegment = "BudgetExhaustedSegment";
    /// <summary>A printed purchase row that no event cites and whose amount is not readable as a money value.</summary>
    public const string UncitedRow = "UncitedRow";
    /// <summary>A purchase row was kept but its amount is missing or unreadable: the line has a null amount to review.</summary>
    public const string UnreadAmount = "UnreadAmount";
}

/// <summary>
/// How a box was obtained. Detected: the transcriber drew a region around this single printed line. Estimated: the line's
/// position is a share of a multi-line region (e.g. a table), so it may fall on a neighbouring printed row. Refined: an
/// estimated box snapped by deterministic image analysis to a single band of printed text, accepted only when coherent.
/// Never present an Estimated box as precise.
/// </summary>
public enum AiBoxQuality { Detected, Estimated, Refined }

/// <summary>Role of a layout line inside its region: plain text, a table column header row, or a table data row.</summary>
public enum AiLayoutRole { Text, TableHeader, TableRow }

/// <summary>
/// Printed lines read by the transcriber, in reading order. A null box means the position is unknown. For table rows,
/// Cells holds the printed cells in column order ("" for an explicitly empty cell) and Text the cells joined by one space.
/// </summary>
public sealed record AiLayoutLine(string Text, AiBoundingBox? Bbox, AiBoxQuality Quality = AiBoxQuality.Detected,
    AiLayoutRole Role = AiLayoutRole.Text, IReadOnlyList<string>? Cells = null);
public sealed record AiReceiptLayout(IReadOnlyList<AiLayoutLine> Lines, bool Incomplete);

/// <summary>
/// Interpreter output: roles assigned by ID to printed fragments and printed tokens, never values. Fact kinds: Merchant (banner),
/// LegalName, VatNumber, Address, Date, Time, Number, Currency, Total. Parent is the L ID of the article row a Note belongs to.
/// </summary>
public sealed record AiReceiptFactRef(string Kind, IReadOnlyList<string> Refs, string? Token);
public sealed record AiReceiptEventRef(string Kind, IReadOnlyList<string> Refs, string? Amount, string? Quantity,
    string? UnitPrice, string? VatRate, string? Method, string? Parent = null);
/// <summary>The v5 contract answers facts as an object with one key per fact; v3/v4 answered an array: both are read.</summary>
public sealed record AiReceiptReferences(
    [property: JsonConverter(typeof(AiReceiptFactsJsonConverter))] IReadOnlyList<AiReceiptFactRef> Facts,
    IReadOnlyList<AiReceiptEventRef> Events);

public sealed record AiProductDecision(string LineId, string Decision, string? CandidateProductId, string? CandidateFormatId,
    string? ProposedName, string? ProposedBrand, string? ProposedFormat, IReadOnlyList<string> EvidenceRefs, string? Reason,
    string? Uncertainty, string? ProposedVariant = null);
public sealed record AiProductResolution(IReadOnlyList<AiProductDecision> Decisions);
public sealed record AiMerchandiseDecision(string CorrelationId, string Decision, string? MerchandiseProductId,
    string? ProposedCanonicalName, string? CategoryCandidateId, string? Reason);
public sealed record AiMerchandiseClassification(IReadOnlyList<AiMerchandiseDecision> Decisions);
public sealed record AiNutritionValue(string Code,
    [property: JsonConverter(typeof(AiNutritionDecimalJsonConverter))] string? Value,
    [property: JsonConverter(typeof(AiNutritionDecimalJsonConverter))] string? Bound, string? Unit, string Qualifier,
    string RawText, IReadOnlyList<AiEvidence> Evidence);
public sealed record AiNutritionBasis(string BasisKind,
    [property: JsonConverter(typeof(AiNutritionDecimalJsonConverter))] string? BaseQuantity, string? BaseUnit, string? Label,
    IReadOnlyList<AiNutritionValue> Nutrients);
/// <summary>Label images in which part of the nutrition table was found; Incomplete when it is cut off, blurred or partly outside.</summary>
public sealed record AiNutritionCoverage(IReadOnlyList<int> Pages, bool Incomplete);
public sealed record AiNutritionWeight(string Kind,
    [property: JsonConverter(typeof(AiNutritionDecimalJsonConverter))] string Value, string Unit, string PrintedText, int Image);
public sealed record AiNutritionExtraction(IReadOnlyList<AiNutritionBasis> Bases, AiNutritionCoverage Coverage,
    IReadOnlyList<string> Warnings, IReadOnlyList<AiNutritionWeight> Weights);

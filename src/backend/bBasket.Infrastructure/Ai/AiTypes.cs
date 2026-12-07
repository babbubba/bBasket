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
    NoCompliantEndpoint,
    /// <summary>The output budget ran out while the model was still reasoning: no usable answer (finish=length, reasoning took the budget).</summary>
    ReasoningBudgetExhausted
}

/// <summary>
/// How a specialist's model may reason (pinned in the AI configuration revision). Off = bBasket default: no reasoning, sent explicitly
/// where the provider supports it. Effort / Budget = reasoning enabled with an effort level or a reasoning token budget, only when the
/// model declares that capability. ModelDefault = the model's own default, sent as "no reasoning parameter".
/// </summary>
public enum AiReasoningMode { Off, Effort, Budget, ModelDefault }

/// <param name="Effort">Effort level for <see cref="AiReasoningMode.Effort"/> (one of the model's supported efforts); null otherwise.</param>
/// <param name="MaxTokens">Reasoning token budget for <see cref="AiReasoningMode.Budget"/>; null otherwise.</param>
public sealed record AiReasoningSetting(AiReasoningMode Mode, string? Effort = null, int? MaxTokens = null);

public sealed record AiFailure(AiFailureCode Code, bool Transient = false, TimeSpan? RetryAfter = null, string? Detail = null);
public sealed record AiImage(ReadOnlyMemory<byte> Bytes, string MimeType);
public sealed record AiInput(string Text, IReadOnlyList<AiImage> Images, IReadOnlySet<string>? AllowedSubjectIds = null,
    IReadOnlySet<string>? AllowedCandidateIds = null)
{
    public override string ToString() => nameof(AiInput);
}

/// <param name="Reasoning">Pinned reasoning setting; null = revision saved before per-specialist reasoning existed (legacy: no reasoning
/// parameter is sent, Sparky keeps the deployment's DisableThinking behaviour).</param>
/// <param name="MaxOutputTokens">Pinned generation budget (reasoning + visible output); null = the contract's default budget.</param>
public sealed record AiModelPin(AiSpecialist Specialist, AiProviderKind Provider, string Model,
    string ServerModelId, bool StructuredOutput, string Version, AiReasoningSetting? Reasoning = null, int? MaxOutputTokens = null);

/// <param name="SettingsVersion">
/// Version of the provider settings the job was pinned with and that the harness verified (ADR-34). The provider compares it with the
/// version of the very connection (URL and key) it is about to use and refuses on a difference, so a change between the check and the
/// call cannot send the job to another endpoint or with another key. Null = no fence (direct calls, fake, probe).
/// </param>
/// <param name="Trace">
/// Filled by the provider at the moment the request leaves the process (ADR-35), so the usage ledger knows what was sent even
/// when no result comes back (timeout, cancellation, transport error). Null = the caller does not meter the call.
/// </param>
public sealed record AiRequest(AiModelPin Pin, Guid CorrelationId, string Instructions, JsonElement Schema,
    AiInput Input, int MaxOutputTokens, long? SettingsVersion = null, AiDispatchTrace? Trace = null);

/// <summary>
/// What a provider recorded when it sent a request. Written just before the request leaves the process, from the same connection
/// snapshot that built the body; read by the caller after the call ended in any way. A null field = nothing was sent.
/// </summary>
public sealed class AiDispatchTrace
{
    private string? dataPolicy;

    /// <summary>The data policy (<see cref="AiDataModes"/> name) the request body carried; null when no request was sent.</summary>
    public string? DataPolicy => Volatile.Read(ref dataPolicy);

    internal void Sent(AiDataMode mode) => Volatile.Write(ref dataPolicy, AiDataModes.Name(mode));

    public override string ToString() => nameof(AiDispatchTrace);
}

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

/// <summary>
/// NormalizedBbox/GeometryVersion (GEO-G4b, additive, omitted when null): on a page transcribed on its normalized image, the
/// exact box as read, in unit coordinates of the whole normalized page, and the page geometry version; Bbox is then the
/// enclosing rectangle in the derivative band (contract C). Null for pages read on the current derivative and older checkpoints.
/// </summary>
public sealed record AiEvidence(string FieldPath, int PageIndex, string? PrintedText, AiBoundingBox? Bbox, string ReadStatus,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AiBoundingBox? NormalizedBbox = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GeometryVersion = null);
public sealed record AiBoundingBox(decimal X, decimal Y, decimal Width, decimal Height);
public sealed record AiReceiptMerchant(string? ChainName, string? LegalName, string? VatNumber, string? StoreAddress,
    string? StoreCode, IReadOnlyList<AiEvidence> Evidence);
public sealed record AiReceiptDocument(string? LocalDate, string? LocalTime, string? Timezone, string? Number,
    string? Currency, string? Total, string? TaxTotal, IReadOnlyList<AiEvidence> Evidence);
public sealed record AiReceiptCoverage(IReadOnlyList<int> Pages, bool Incomplete);
/// <summary>
/// BoxQuality is an AiBoxQuality name; null = unknown (checkpoints written before X2). The canonical-evidence fields (ADR-36,
/// all optional, omitted from the checkpoint JSON when null so older checkpoints and unchanged paths stay byte-identical):
/// Role is an AiLayoutRole name, Cells the printed table cells in column order ("" kept), TranscriberText the transcriber's own
/// text of the row when it differs from the canonical RawText, RawBbox the box before refinement, Provenance where the row
/// was read, Conflicts the disagreements found while reading it. TranscriberText and conflict texts are private printed content.
/// NormalizedBbox/GeometryVersion: as on <see cref="AiEvidence"/> (GEO-G4b), the exact box of Bbox on the normalized page.
/// </summary>
public sealed record AiReceiptFragment(string FragmentId, int PageIndex, string? SegmentId, int Order, string RawText,
    string Kind, AiBoundingBox? Bbox, string? BoxQuality = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Role = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Cells = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TranscriberText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AiBoundingBox? RawBbox = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AiEvidenceProvenance? Provenance = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<AiEvidenceConflict>? Conflicts = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AiBoundingBox? NormalizedBbox = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GeometryVersion = null);
/// <summary>
/// AnnotationFragmentIds: printed annotation rows (promotion label, offer text) that belong to this line; null in checkpoints
/// written before X2. AmountAssociation: AiAmountAssociation name of the spatial check of the line's amount (ADR-36); null =
/// not assessed (checkpoints written before EV), omitted from the checkpoint JSON when null.
/// </summary>
public sealed record AiReceiptLine(int Sequence, string RawText, string Kind, string? Quantity, string QuantitySource,
    string? SaleUnit, string? UnitPrice, string UnitPriceSource, string? LineAmount, string? VatRate,
    string? PrintedProductCode, int PageIndex, IReadOnlyList<string> FragmentIds, IReadOnlyList<AiEvidence> Evidence,
    IReadOnlyList<string>? AnnotationFragmentIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AmountAssociation = null);
public sealed record AiReceiptAdjustment(IReadOnlyList<string> FragmentIds, string RawText, int? LineSequence,
    string? Amount, string Kind, string Inclusion, string PromotionKind, IReadOnlyList<AiEvidence> Evidence);
public sealed record AiReceiptPayment(IReadOnlyList<string> FragmentIds, string Method, string? Amount,
    string? Tendered, string? Change, string RawText, IReadOnlyList<AiEvidence> Evidence);
/// <summary>
/// SpatialRule (ADR-36, additive): version of the spatial association rule that assessed this segment (ReceiptSpatialRules.Version),
/// recorded once per segment checkpoint; null = not assessed (checkpoints written before EV), omitted from the JSON when null.
/// When it is set, every line was assessed: a line without an association is never trusted.
/// </summary>
public sealed record AiReceiptExtraction(AiReceiptMerchant Merchant, AiReceiptDocument Document, AiReceiptCoverage Coverage,
    IReadOnlyList<AiReceiptFragment> Fragments, IReadOnlyList<AiReceiptLine> Lines, IReadOnlyList<AiReceiptAdjustment> Adjustments,
    IReadOnlyList<AiReceiptPayment> Payments, IReadOnlyList<string> Warnings, IReadOnlyList<ReceiptAnomaly>? Anomalies = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SpatialRule = null);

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
    /// <summary>
    /// ADR-36: the amount (or an optional field) the answer associates with a row is printed where it cannot belong to it (on
    /// another accepted event's row, or in crossed vertical order): the amount is dropped, the row is kept for review.
    /// </summary>
    public const string AmountAssociationConflict = "AmountAssociationConflict";
    /// <summary>ADR-36: two tile reads of the same printed row disagreed (or the row was read twice); the alternative read is kept for review.</summary>
    public const string TileMergeConflict = "TileMergeConflict";
}

/// <summary>Assembler reasons of the canonical-evidence checks (ADR-36). Constants, never model text.</summary>
public static class ReceiptAnomalyReasons
{
    /// <summary>UncoveredAmount: a row cited as a Note whose visual row prints an amount no event cites.</summary>
    public const string EconomicRowAsNote = "EconomicRowAsNote";
    /// <summary>DroppedField: an optional field (quantity, unit price, VAT rate) printed outside the row of its event.</summary>
    public const string SpatialConflict = "SpatialConflict";
    /// <summary>UncoveredAmount: the transcriber's text of a row disagrees with its cells.</summary>
    public const string TextCellsDisagree = AiEvidenceConflictCodes.TextCellsDisagree;
    /// <summary>UncoveredAmount: the transcriber's text of a row prints an amount that its cells do not.</summary>
    public const string AmountOnlyInText = AiEvidenceConflictCodes.AmountOnlyInText;
    /// <summary>
    /// AmountAssociationConflict (amounts kept, line at most Unverified): the same printed row is cited by two purchase or
    /// adjustment events; which one it belongs to is for the owner to say.
    /// </summary>
    public const string RowCitedByTwoEvents = "RowCitedByTwoEvents";
    /// <summary>
    /// UncitedRow: printed text nothing cites lies on the visual row of an accepted amount that is not printed beside its own
    /// text (stacked or amount-only): the amount may belong to that uncited row.
    /// </summary>
    public const string UncitedTextOnAmountRow = "UncitedTextOnAmountRow";
    /// <summary>
    /// UncoveredAmount: a row cited as informational (Info) before the printed total prints an amount that is neither a
    /// settled amount (total, payment) nor the running subtotal of the rows above it: an economic row read as information.
    /// </summary>
    public const string EconomicRowAsInfo = "EconomicRowAsInfo";
}

/// <summary>Warnings of the canonical-evidence checks and recoveries (ADR-36). Constants, never model text.</summary>
public static class ReceiptExtractionWarnings
{
    /// <summary>An accepted amount whose association with its row cannot be verified from the geometry (no or ambiguous boxes).</summary>
    public const string AmountAssociationUnverified = "AmountAssociationUnverified";
    /// <summary>A purchase amount recovered from the single unused money token of the row's verified visual row.</summary>
    public const string AmountFromVisualRow = "AmountFromVisualRow";
    /// <summary>The total recovered from the row adjacent to its label (no boxes, single money token there).</summary>
    public const string TotalFromAdjacentRow = "TotalFromAdjacentRow";
    /// <summary>Two tile reads of the same printed row disagreed; one was kept and the other recorded as a conflict.</summary>
    public const string TileReadDisagreement = AiEvidenceConflictCodes.TileReadDisagreement;
    /// <summary>The transcriber's text of a row disagrees with its cells in words only (no amount differs): the cells are canonical.</summary>
    public const string TextCellsDisagree = AiEvidenceConflictCodes.TextCellsDisagree;
    /// <summary>Uncited printed text lies on the visual row of an amount printed beside its own text (or may lie there).</summary>
    public const string UncitedTextOnAmountRow = ReceiptAnomalyReasons.UncitedTextOnAmountRow;
    /// <summary>
    /// A total or payment cited by its amount box alone took, as its label, the only uncited text box surely on the same visual
    /// row (label and amount printed in separate boxes).
    /// </summary>
    public const string LabelFromVisualRow = "LabelFromVisualRow";
}

/// <summary>
/// Spatial check of the association between a line and its printed amount (ADR-36, rule spatial-v1). NotAssessed: no check ran
/// (history, or a path that does not assess). Verified: compatible with every position within tolerance. Conflict: incompatible
/// with every position within tolerance. Unverified: anything else, including missing boxes. Persisted by name: never rename.
/// </summary>
public enum AiAmountAssociation { NotAssessed, Verified, Unverified, Conflict }

/// <summary>How the tile merge produced a layout row (ADR-36 §7). Single: the segment was read in one call.</summary>
public enum AiMergeOutcome { Single, CutKept, FusedFuller, ConflictKept }

/// <summary>
/// Where a printed row was read. TranscriberContract is the pinned transcriber contract version (receipt-layout-v1 or
/// receipt-layout-json-v1), Provider an AiProviderKind name, TileIndex/TileCount the tile of the segment (null = unknown),
/// MergeOutcome an AiMergeOutcome name. No free model identifier beyond the pin already recorded.
/// </summary>
public sealed record AiEvidenceProvenance(string TranscriberContract,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Provider = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TileIndex = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TileCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MergeOutcome = null);

/// <summary>
/// A disagreement found while reading a printed row (code from AiEvidenceConflictCodes), never discarded silently.
/// AlternativeText is the other read (private printed content: shown only in the owner's review, never logged).
/// </summary>
public sealed record AiEvidenceConflict(string Code,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AlternativeText = null);

public static class AiEvidenceConflictCodes
{
    /// <summary>The transcriber's text is not an ordered word subsequence of the row's cells.</summary>
    public const string TextCellsDisagree = "TextCellsDisagree";
    /// <summary>The transcriber's text prints an amount that the row's cells do not.</summary>
    public const string AmountOnlyInText = "AmountOnlyInText";
    /// <summary>Two tiles read the same physical row differently.</summary>
    public const string TileReadDisagreement = "TileReadDisagreement";
    /// <summary>Two tiles read the same physical row with different money tokens.</summary>
    public const string TileEconomicDisagreement = "TileEconomicDisagreement";
    /// <summary>Both tiles kept their read of the same physical row: one read is kept, the other recorded.</summary>
    public const string TileRowDuplicated = "TileRowDuplicated";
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
/// Canonical-evidence fields (ADR-36, optional, null = not provided): TranscriberText is the transcriber's own text of the row
/// when it differs from Text; RawBbox the box before refinement (same coordinates as Bbox); Conflicts the disagreements found
/// while reading or merging the row; TileIndex the tile it was read in and MergeOutcome how the tile merge kept it.
/// </summary>
public sealed record AiLayoutLine(string Text, AiBoundingBox? Bbox, AiBoxQuality Quality = AiBoxQuality.Detected,
    AiLayoutRole Role = AiLayoutRole.Text, IReadOnlyList<string>? Cells = null, string? TranscriberText = null,
    AiBoundingBox? RawBbox = null, IReadOnlyList<AiEvidenceConflict>? Conflicts = null, int? TileIndex = null,
    AiMergeOutcome? MergeOutcome = null);
/// <summary>
/// TileCount: number of tiles the segment was read in (ADR-36 provenance); null = unknown or not recorded. Tiling: how a segment
/// read in several tiles was cut and merged (diagnostics only; null for a segment read in one call).
/// </summary>
public sealed record AiReceiptLayout(IReadOnlyList<AiLayoutLine> Lines, bool Incomplete, int? TileCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AiTilingTrace? Tiling = null);

/// <summary>
/// Tiling diagnostics of one segment (GEO G2). Version identifies the cut and merge rules (tiles-v2: cuts in the whitespace between
/// printed rows, merge by sequence). Cuts: one entry per cut between consecutive tiles, top to bottom: "gap" when both edges of the
/// overlap lie in whitespace, otherwise "fixed:" and the reason the planned cut was kept (no-rows, no-gap).
/// </summary>
public sealed record AiTilingTrace(string Version, IReadOnlyList<string> Cuts);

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

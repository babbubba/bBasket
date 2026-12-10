namespace bBasket.Infrastructure.Diagnostics;

// Seam of the structured extraction diagnostics (ADR-36 §6, RECEIPT-EVIDENCE-PLAN §9; contract EV00). Options, storage,
// retention, index and endpoints belong to WP-E. The default registration is the disabled implementation: no capture, no
// storage, no overhead beyond the Enabled check.

/// <summary>
/// Where an artifact belongs: one attempt of one extraction job, one segment, optionally one tile (null = segment level).
/// Identifiers only: never printed content.
/// </summary>
public sealed record ExtractionDiagnosticScope(Guid WorkspaceId, Guid JobId, Guid DraftId, int Attempt, int PageIndex,
    int SegmentIndex, int? TileIndex = null);

/// <summary>Stage names of the artifacts (schema extraction-diagnostics-v1). Constants, never model text.</summary>
public static class ExtractionDiagnosticStages
{
    /// <summary>SHA-256 and size of the tile image sent to the transcriber, never its bytes.</summary>
    public const string TileImage = "tile-image";
    /// <summary>Contract, version, provider and model of the pin used for the call.</summary>
    public const string Pin = "pin";
    /// <summary>Text the transcriber returned (no headers, no keys).</summary>
    public const string TranscriberRaw = "transcriber-raw";
    public const string LayoutParsed = "layout-parsed";
    public const string LayoutRefined = "layout-refined";
    /// <summary>Why the box refiner kept boxes of a tile Estimated (refine-v2 veto: reason, line range, drift, pitch; no text).</summary>
    public const string RefinerVetoes = "refiner-vetoes";
    public const string LayoutMerged = "layout-merged";
    /// <summary>Canonical evidence of the segment (lines, cells, tokens, boxes, provenance, conflicts).</summary>
    public const string Evidence = "evidence";
    public const string InterpreterPrompt = "interpreter-prompt";
    /// <summary>Text the interpreter returned (no headers, no keys).</summary>
    public const string InterpreterRaw = "interpreter-raw";
    /// <summary>Outcomes of the spatial association checks (rule spatial-v1).</summary>
    public const string SpatialOutcomes = "spatial-outcomes";
    public const string Assembled = "assembled";
    public const string Ledger = "ledger";
    public const string Anomalies = "anomalies";
}

/// <summary>
/// Optional capture of extraction artifacts for private diagnosis. Callers check <see cref="Enabled"/> before building any
/// artifact. Content is private receipt data: an implementation stores it only in the owning workspace's private storage with
/// a short retention, never logs it, and never lets a capture failure change or fail the extraction.
/// </summary>
public interface IExtractionDiagnostics
{
    /// <summary>False when capture is disabled (the default): callers then build and send nothing.</summary>
    bool Enabled { get; }

    /// <summary>Records one artifact of <paramref name="stage"/> (an ExtractionDiagnosticStages name); content is serialized as JSON.</summary>
    ValueTask CaptureAsync(ExtractionDiagnosticScope scope, string stage, object content, CancellationToken ct);
}

/// <summary>Default implementation: capture disabled, nothing recorded.</summary>
public sealed class DisabledExtractionDiagnostics : IExtractionDiagnostics
{
    public static DisabledExtractionDiagnostics Instance { get; } = new();

    public bool Enabled => false;

    public ValueTask CaptureAsync(ExtractionDiagnosticScope scope, string stage, object content, CancellationToken ct)
        => ValueTask.CompletedTask;
}

using bBasket.Infrastructure.Ai;

namespace bBasket.Infrastructure.Extraction;

// Canonical evidence of one receipt segment (ADR-36, RECEIPT-EVIDENCE-PLAN §3). One representation, built deterministically
// from the layout (native or JSON) and used by prompt, assembler, checkpoint and diagnostics. This file holds the records
// only (contract EV00); the builder belongs to WP-A. Every field added by ADR-36 is optional with a neutral default, so the
// native path (Text = cells joined, no conflicts) keeps the same IDs, tokens and prompt byte for byte.

/// <summary>A range of a line's canonical text (UTF-16 offsets): Start is the first character, Length may be 0 (empty cell).</summary>
internal readonly record struct EvidenceSpan(int Start, int Length);

/// <summary>
/// A printed line of the segment, ID L{n} in print order (Order = n). Text is the canonical printed text: for a row with cells,
/// the non-empty cells joined by one space (as the native reader does); otherwise the printed text. Bbox is the refined box in
/// segment coordinates (null = position unknown), RawBbox the box before refinement, BoxQuality an AiBoxQuality name.
/// Cells are the printed cells in column order ("" kept) and CellSpans, index for index, where each cell lies in Text (null when
/// the cell is not part of Text, e.g. an empty cell). TranscriberText is the transcriber's own text when it differs from Text.
/// Provenance says where the line was read; Conflicts are the disagreements found while reading it (never dropped silently).
/// </summary>
internal sealed record EvidenceLine(string Id, int Order, string Text, AiBoundingBox? Bbox,
    string BoxQuality = nameof(AiBoxQuality.Detected), AiLayoutRole Role = AiLayoutRole.Text, IReadOnlyList<string>? Cells = null,
    IReadOnlyList<EvidenceSpan?>? CellSpans = null, string? TranscriberText = null, AiBoundingBox? RawBbox = null,
    AiEvidenceProvenance? Provenance = null, IReadOnlyList<AiEvidenceConflict>? Conflicts = null);

/// <summary>
/// A candidate printed token, ID N{n}, read from the canonical Text of line FragmentId (the line's L ID). Form is date, time,
/// serial, currency, money, integer, decimal or rate; Value the parsed number. CellIndex is the cell the token is printed in
/// (null = no cells or not inside one), Span its place in Text. Tokens are never persisted: they are recomputed from Text.
/// </summary>
internal sealed record EvidenceToken(string Id, string FragmentId, string Printed, string Form, decimal? Value,
    int? CellIndex = null, EvidenceSpan? Span = null);

/// <summary>
/// The canonical evidence of one segment: lines (Fragments, by L ID, in print order) and tokens (by N ID, in print order).
/// LayoutIncomplete is the layout's own flag; Provenance the segment-level provenance (transcriber contract, provider, tile
/// count), null when not recorded.
/// </summary>
internal sealed record ReceiptEvidence(IReadOnlyDictionary<string, EvidenceLine> Fragments,
    IReadOnlyDictionary<string, EvidenceToken> Tokens, bool LayoutIncomplete, AiEvidenceProvenance? Provenance = null);

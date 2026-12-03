using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using bBasket.Infrastructure.Ai;

namespace bBasket.Infrastructure.Extraction;

// Canonical evidence of one receipt segment (ADR-36, RECEIPT-EVIDENCE-PLAN §3). One representation, built deterministically
// from the layout (native or JSON) by ReceiptEvidence.Build and used by prompt, assembler, checkpoint and diagnostics. Every
// field added by ADR-36 is optional with a neutral default, so the native path (Text = cells joined, no conflicts) keeps the
// same IDs, tokens and prompt byte for byte.

/// <summary>A range of a line's canonical text (UTF-16 offsets): Start is the first character, Length may be 0 (empty cell).</summary>
internal readonly record struct EvidenceSpan(int Start, int Length)
{
    public bool Contains(EvidenceSpan inner) => inner.Start >= Start && inner.Start + inner.Length <= Start + Length;
}

/// <summary>
/// A printed line of the segment, ID L{n} in print order (Order = n). Text is the canonical printed text: for a row with cells,
/// the non-empty cells joined by one space (as the native reader does); otherwise the printed text. Bbox is the refined box in
/// segment coordinates (null = position unknown), RawBbox the box before refinement, BoxQuality an AiBoxQuality name.
/// Cells are the printed cells in column order ("" kept) and CellSpans, index for index, where each cell lies in Text (null when
/// the cell is not part of Text, e.g. an empty cell). TranscriberText is the transcriber's own text when it differs from Text.
/// Provenance says where the line was read; Conflicts are the disagreements found while reading it (never dropped silently).
/// CellSpans are derived from Text and Cells (recomputed by Build, never persisted): they are left out of JSON so the evidence
/// of rows whose text and cells did not change serializes exactly as before ADR-36.
/// </summary>
internal sealed record EvidenceLine(string Id, int Order, string Text, AiBoundingBox? Bbox,
    string BoxQuality = nameof(AiBoxQuality.Detected), AiLayoutRole Role = AiLayoutRole.Text, IReadOnlyList<string>? Cells = null,
    [property: JsonIgnore] IReadOnlyList<EvidenceSpan?>? CellSpans = null, string? TranscriberText = null, AiBoundingBox? RawBbox = null,
    AiEvidenceProvenance? Provenance = null, IReadOnlyList<AiEvidenceConflict>? Conflicts = null)
{
    /// <summary>
    /// The checkpoint form of this line (wire fragment). Text is the canonical printed text; the ADR-36 fields are carried as they
    /// are, null when absent, and Role only for table rows (a plain text row keeps the checkpoint shape it had before ADR-36).
    /// </summary>
    public AiReceiptWireFragment ToWireFragment(int pageIndex, string? segmentId)
        => new(Id, pageIndex, segmentId, Order, Text, Bbox, BoxQuality, Role == AiLayoutRole.Text ? null : Role.ToString(), Cells,
            TranscriberText, RawBbox, Provenance, Conflicts is { Count: > 0 } ? Conflicts : null);
}

/// <summary>
/// A candidate printed token, ID N{n}, read from the canonical Text of line FragmentId (the line's L ID). Form is date, time,
/// serial, currency, money, integer, decimal or rate; Value the parsed number. CellIndex is the cell the token is printed in
/// (null = no cells or not inside one), Span its place in Text. Tokens are never persisted: they are recomputed from Text, and
/// CellIndex/Span are left out of JSON (derived, see EvidenceLine).
/// </summary>
internal sealed record EvidenceToken(string Id, string FragmentId, string Printed, string Form, decimal? Value,
    [property: JsonIgnore] int? CellIndex = null, [property: JsonIgnore] EvidenceSpan? Span = null);

/// <summary>
/// The canonical evidence of one segment: lines (Fragments, by L ID, in print order) and tokens (by N ID, in print order).
/// LayoutIncomplete is the layout's own flag; Provenance the segment-level provenance (transcriber contract, provider, tile
/// count), null when not recorded.
/// </summary>
internal sealed record ReceiptEvidence(IReadOnlyDictionary<string, EvidenceLine> Fragments,
    IReadOnlyDictionary<string, EvidenceToken> Tokens, bool LayoutIncomplete, AiEvidenceProvenance? Provenance = null)
{
    /// <summary>Above this many printed tokens a segment is not interpreted (context limit).</summary>
    internal const int MaxTokens = 2000;

    private static readonly Regex PrintedToken = new(
        """(?<date>\b[0-9]{1,2}[/.-][0-9]{1,2}[/.-][0-9]{2,4}\b)|(?<time>\b[0-9]{1,2}:[0-9]{2}(?::[0-9]{2})?\b)|(?<serial>\b[0-9]+[-/][0-9]+\b)|(?<currency>€|\b(?:EUR|EURO)\b)|(?<number>(?<![0-9.,])[+\-−]?(?:(?:[0-9]{1,3}(?:\.[0-9]{3})+,[0-9]{1,6})|(?:[0-9]+(?:[.,][0-9]{1,6})?))(?:[\-−]|\s*%)?(?![0-9.,]))""",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly string[] Forms = ["date", "time", "serial", "currency", "number"];

    /// <summary>
    /// Builds the canonical evidence of a segment layout: one line per layout line (L IDs in print order) and one token per
    /// printed date, time, serial, currency, amount and rate of each line's canonical Text (N IDs in print order). Each token
    /// knows the cell it is printed in. The layout's transcriber text, raw box and conflicts are carried unchanged; line
    /// provenance is the segment provenance completed with the line's tile and merge outcome (none without segment provenance).
    /// Null when the segment prints more than <see cref="MaxTokens"/> tokens.
    /// </summary>
    public static ReceiptEvidence? Build(AiReceiptLayout layout, AiEvidenceProvenance? provenance = null)
    {
        var fragments = new Dictionary<string, EvidenceLine>(StringComparer.Ordinal);
        var tokens = new Dictionary<string, EvidenceToken>(StringComparer.Ordinal);
        foreach (var line in layout.Lines)
        {
            var spans = CellSpansOf(line.Text, line.Cells);
            var lineProvenance = provenance is null ? null : provenance with
            {
                TileIndex = line.TileIndex ?? provenance.TileIndex,
                MergeOutcome = line.MergeOutcome?.ToString() ?? provenance.MergeOutcome,
            };
            var fragment = new EvidenceLine($"L{fragments.Count + 1}", fragments.Count + 1, line.Text, line.Bbox, line.Quality.ToString(),
                line.Role, line.Cells, spans, line.TranscriberText, line.RawBbox, lineProvenance,
                line.Conflicts is { Count: > 0 } conflicts ? conflicts : null);
            fragments.Add(fragment.Id, fragment);
            foreach (var (span, printed, form, value) in Read(line.Text))
            {
                if (tokens.Count == MaxTokens) return null;
                var id = $"N{tokens.Count + 1}";
                tokens.Add(id, new EvidenceToken(id, fragment.Id, printed, form, value, CellOf(span, spans), span));
            }
        }
        return new ReceiptEvidence(fragments, tokens, layout.Incomplete, provenance);
    }

    /// <summary>
    /// Printed tokens of a text, in order: span, printed form, kind (date, time, serial, currency, money, integer, decimal or rate)
    /// and parsed value of numbers. A number that does not parse is not a token.
    /// </summary>
    internal static IEnumerable<(EvidenceSpan Span, string Printed, string Form, decimal? Value)> Read(string text)
    {
        foreach (Match match in PrintedToken.Matches(text))
        {
            var form = Forms.First(name => match.Groups[name].Success);
            decimal? value = null;
            if (form == "number")
            {
                if (ReadNumber(match.Value) is not { } number) continue;
                (form, value) = number;
            }
            yield return (new EvidenceSpan(match.Index, match.Length), match.Value, form, value);
        }
    }

    /// <summary>
    /// Where each cell lies in the canonical text, index for index (null for an empty cell), when the text is exactly the
    /// non-empty cells joined by one space; null when there are no cells or the text is not their join (cells unknown to it).
    /// </summary>
    internal static EvidenceSpan?[]? CellSpansOf(string text, IReadOnlyList<string>? cells)
    {
        if (cells is null || !cells.Any(cell => cell.Length > 0)) return null;
        if (!string.Equals(text, string.Join(' ', cells.Where(cell => cell.Length > 0)), StringComparison.Ordinal)) return null;
        var spans = new EvidenceSpan?[cells.Count];
        var offset = 0;
        for (var index = 0; index < cells.Count; index++)
        {
            if (cells[index].Length == 0) continue;
            spans[index] = new EvidenceSpan(offset, cells[index].Length);
            offset += cells[index].Length + 1;
        }
        return spans;
    }

    private static int? CellOf(EvidenceSpan token, IReadOnlyList<EvidenceSpan?>? spans)
    {
        if (spans is null) return null;
        for (var index = 0; index < spans.Count; index++)
            if (spans[index] is { } cell && cell.Contains(token)) return index;
        return null;
    }

    private static (string Form, decimal Value)? ReadNumber(string printed)
    {
        var amount = printed.TrimEnd('%').TrimEnd().Replace('−', '-');
        if (amount.EndsWith('-')) amount = "-" + amount[..^1];
        if (amount.Contains(',')) amount = amount.Replace(".", "").Replace(',', '.');
        if (!decimal.TryParse(amount, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
            return null;
        var places = amount.Contains('.') ? amount.Length - amount.LastIndexOf('.') - 1 : 0;
        return (printed.EndsWith('%') ? "rate" : places switch { 2 => "money", 0 => "integer", _ => "decimal" }, value);
    }

    /// <summary>
    /// The conflict between a transcriber's own text of a row and the row's canonical text (its cells joined), or null when there
    /// is none. No conflict when the transcriber's words are an ordered subsequence of the cells' words (case ignored): the model
    /// wrote only part of the row, typically the description. Otherwise AmountOnlyInText when the transcriber's text prints a money
    /// amount (by value, counting repeats) that the cells do not, else TextCellsDisagree; AlternativeText is the transcriber's text.
    /// </summary>
    internal static AiEvidenceConflict? TextConflict(string transcriberText, string canonicalText)
    {
        if (IsOrderedSubsequence(Words(transcriberText), Words(canonicalText))) return null;
        var printed = Read(canonicalText).Where(token => token.Form == "money").Select(token => token.Value!.Value).ToList();
        var extra = false;
        foreach (var amount in Read(transcriberText).Where(token => token.Form == "money").Select(token => token.Value!.Value))
            if (!printed.Remove(amount)) extra = true;
        return new AiEvidenceConflict(extra ? AiEvidenceConflictCodes.AmountOnlyInText : AiEvidenceConflictCodes.TextCellsDisagree,
            transcriberText);
    }

    private static string[] Words(string text)
        => text.ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static bool IsOrderedSubsequence(string[] part, string[] whole)
    {
        var index = 0;
        foreach (var word in whole)
            if (index < part.Length && string.Equals(word, part[index], StringComparison.Ordinal)) index++;
        return index == part.Length;
    }
}

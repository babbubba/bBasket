using System.Text.RegularExpressions;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Imaging;
using SkiaSharp;

namespace bBasket.Infrastructure.Extraction;

/// <summary>
/// Deterministic refinement of Estimated layout boxes against the printed rows of the image actually sent to the transcriber
/// (rule spatial-v3, GEO G1). Contract: returns a layout with the same lines in the same order and the same text; a line may only
/// change from Estimated to Refined, and only when its printed row is certain. Detected boxes, lines without a box and every line
/// left Estimated keep their box unchanged. A line whose box changes keeps the transcriber's box as <see cref="AiLayoutLine.RawBbox"/>
/// (unchanged lines keep RawBbox null: their box is the raw one). Coordinates are normalized to the given image.
/// <para>
/// A group is a run of contiguous Estimated lines sharing one region (same left edge and width, same share height, each line
/// starting where the previous one ends): the even split of one region by <see cref="ReceiptLayoutReader"/>. Consecutive lines
/// with the same box are pieces of one printed row (the reader gives a lone «x» the share of its row) and count as one logical row.
/// The printed rows of the region come from <see cref="ReceiptRowDetector"/> (local angle, fused rows split, QR and logos out).
/// </para>
/// <para>
/// The logical rows are aligned to the printed rows in order (dynamic programming). Allowed: one logical row on one printed row;
/// one logical row on two or three consecutive printed rows (a description and its quantity detail); a printed row nobody read;
/// a logical row without a printed row (cheap only where the region touches the edge of the image, a row cut by the tile).
/// Costs are deterministic cues only: a row with a printed amount should have ink in the amount column, a quantity detail
/// («6 x 0,23») makes a two-row line likely, an unread row with an amount is suspicious, and a printed row off the local pitch
/// grid of its neighbours is not a clean row. The transcriber's even split is never trusted for interior positions (it is
/// exactly what drifts): it only bounds how far a line can move, by the difference between the two counts plus one row.
/// </para>
/// <para>
/// Integrity: a logical row becomes Refined only when its best assignment beats every other assignment of that row (over all
/// complete alignments) by a clear margin, and every printed row it covers lies within 0.35 pitch of the local pitch model, was
/// detected with confidence (paper not curled beyond ±3°) and drifts by less than a pitch (0.9) across its own width.
/// Otherwise it stays Estimated: a wrong Refined box tightens the spatial tolerance from 0.50 to 0.10 and could attest a
/// neighbour's amount, so declared uncertainty is always preferred to precise-but-wrong.
/// </para>
/// </summary>
internal static partial class ReceiptBoxRefiner
{
    private const int MaxSide = 2400;
    private const decimal Epsilon = 0.0005m;

    // Alignment costs, in units of one deterministic cue.
    private const double TwoRowCost = 0.6;
    private const double ThreeRowCost = 1.2;
    private const double QuantityDetailDiscount = 0.5;
    private const double AmountWithoutInkCost = 0.8;
    private const double SkipCost = 0.6;
    private const double SkipPricedRowCost = 0.4;
    private const double SkipMarginRowCost = 0.15;
    /// <summary>A printed row whose centre lies outside the transcriber's region is unlikely to be one of its lines.</summary>
    private const double OutsideRegionMatchCost = 0.3;
    private const double MissAtEdgeCost = 0.5;
    private const double MissInsideCost = 1.5;
    private const double ResidualWeight = 0.5;
    /// <summary>Row centres jitter by up to a fifth of a pitch (short rows, ascenders, detection): no cost below that.</summary>
    private const double ResidualNoise = 0.2;
    /// <summary>Required lead of the best assignment of a row over its second best (a single cue is enough, a tie never is).</summary>
    internal const double UniquenessMargin = 0.45;
    /// <summary>Largest distance (in pitches) of a refined row from the local pitch model of its neighbours.</summary>
    internal const double MaxResidualPitch = 0.35;
    private const double MaxSpanStepPitch = 1.6;
    /// <summary>Lowest detector confidence of a row a box may be refined on (0 = paper curled beyond the angle range).</summary>
    private const double MinRowConfidence = 0.15;
    /// <summary>Largest vertical drift of a row across its own ink (tilt x width), in pitches, for an axis-aligned Refined box.</summary>
    private const double MaxDriftPitch = 0.9;
    /// <summary>Narrowest region (in pitches) whose amount column is a cue: a printed row, not a single price cell.</summary>
    private const double MinAmountCueWidthPitch = 6;

    [GeneratedRegex(@"(?<![\p{L}\d])(?:n\.?\s*)?\d{1,4}(?:[.,]\d{1,3})?\s*[xX×*]\s*\d{1,5}[.,]\d{2,3}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex QuantityDetail();

    public static AiReceiptLayout Refine(byte[] jpeg, AiReceiptLayout layout)
    {
        if (FindGroups(layout.Lines).Count == 0) return layout;
        try
        {
            using var data = SKData.CreateCopy(jpeg);
            using var codec = SKCodec.Create(data);
            if (codec is null) return layout;
            using var decoded = SKBitmap.Decode(codec);
            if (decoded is null || decoded.Width < 8 || decoded.Height < 8) return layout;
            using var scaled = Scale(decoded);
            return Refine(GrayImage.FromBitmap(scaled ?? decoded), layout);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Refinement is an optional improvement: an undecodable image keeps the estimated boxes.
            return layout;
        }
    }

    /// <summary>Refinement on an image already decoded (the image the layout's boxes are normalized to).</summary>
    internal static AiReceiptLayout Refine(GrayImage gray, AiReceiptLayout layout)
    {
        var groups = FindGroups(layout.Lines);
        if (groups.Count == 0) return layout;
        var lines = layout.Lines.ToList();
        var changed = false;
        foreach (var group in groups)
        {
            var refined = RefineGroup(gray, layout.Lines, group);
            if (refined is null) continue;
            for (var index = 0; index < group.Count; index++) lines[group.Start + index] = refined[index];
            changed = true;
        }
        return changed ? layout with { Lines = lines } : layout;
    }

    private static SKBitmap? Scale(SKBitmap source)
    {
        var longest = Math.Max(source.Width, source.Height);
        if (longest <= MaxSide) return null;
        var factor = (double)MaxSide / longest;
        var info = new SKImageInfo(Math.Max(1, (int)Math.Round(source.Width * factor)), Math.Max(1, (int)Math.Round(source.Height * factor)),
            source.ColorType, source.AlphaType);
        return source.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    }

    private readonly record struct Group(int Start, int Count);

    private static List<Group> FindGroups(IReadOnlyList<AiLayoutLine> lines)
    {
        var groups = new List<Group>();
        var start = -1;
        for (var index = 0; index <= lines.Count; index++)
        {
            var continues = index < lines.Count && IsEstimated(lines[index]) &&
                (start < 0 || SameRegion(lines[index - 1].Bbox!, lines[index].Bbox!) || SameBox(lines[index - 1].Bbox!, lines[index].Bbox!));
            if (continues)
            {
                if (start < 0) start = index;
                continue;
            }
            if (start >= 0) groups.Add(new Group(start, index - start));
            start = index < lines.Count && IsEstimated(lines[index]) ? index : -1;
        }
        return groups;
    }

    private static bool IsEstimated(AiLayoutLine line) =>
        line.Quality == AiBoxQuality.Estimated && line.Bbox is { Width: > 0, Height: > 0 };

    private static bool SameRegion(AiBoundingBox previous, AiBoundingBox next) =>
        Math.Abs(previous.X - next.X) <= Epsilon && Math.Abs(previous.Width - next.Width) <= Epsilon &&
        Math.Abs(previous.Height - next.Height) <= Epsilon && Math.Abs(previous.Y + previous.Height - next.Y) <= Epsilon;

    /// <summary>Two lines with the same share of the region: pieces of one printed row (see <see cref="ReceiptLayoutReader"/>).</summary>
    private static bool SameBox(AiBoundingBox previous, AiBoundingBox next) =>
        Math.Abs(previous.X - next.X) <= Epsilon && Math.Abs(previous.Width - next.Width) <= Epsilon &&
        Math.Abs(previous.Height - next.Height) <= Epsilon && Math.Abs(previous.Y - next.Y) <= Epsilon;

    /// <summary>A logical row of the group: its estimated centre and the cues read from its text.</summary>
    private sealed record Logical(double Estimate, bool Amount, bool QuantityDetail, bool Header);

    /// <summary>A printed row of the region: centre, whether it lies inside the declared region, amount ink, pitch residual.</summary>
    private sealed record Printed(PrintedRow Row, double Center, bool Inside, double Residual);

    private static AiLayoutLine[]? RefineGroup(GrayImage gray, IReadOnlyList<AiLayoutLine> lines, Group group)
    {
        var first = lines[group.Start].Bbox!;
        var (width, height) = (gray.Width, gray.Height);
        var left = Math.Clamp((int)Math.Floor((double)first.X * width), 0, width - 1);
        var right = Math.Clamp((int)Math.Ceiling((double)(first.X + first.Width) * width), left + 1, width);
        var share = (double)first.Height * height;
        var regionTop = (double)first.Y * height;
        var rowOf = new int[group.Count];
        for (var index = 1; index < group.Count; index++)
            rowOf[index] = rowOf[index - 1] + (SameBox(lines[group.Start + index - 1].Bbox!, lines[group.Start + index].Bbox!) ? 0 : 1);
        var count = rowOf[^1] + 1;
        var regionBottom = regionTop + share * count;
        if (share < 4 || regionTop < -share || regionBottom > height + share || right - left < 8) return null;

        // The detector sees a few rows of context above and below, so its glyph statistics do not depend on a short group.
        var context = 3 * share;
        var top = Math.Max(0, (int)Math.Floor(regionTop - context));
        var bottom = Math.Min(height, (int)Math.Ceiling(regionBottom + context));
        var model = ReceiptRowDetector.Detect(gray, new PixelRect(left, top, right - left, bottom - top));
        var pitch = model.Pitch is var detected && detected >= 0.5 * share && detected <= 2 * share ? detected : share;
        var others = lines.Where((line, index) => (index < group.Start || index >= group.Start + group.Count) &&
            line.Quality != AiBoxQuality.Estimated && line.Bbox is { Height: > 0 }).Select(line => line.Bbox!).ToArray();
        var candidates = model.Rows.Where(row =>
        {
            var center = (row.Top + row.Bottom) / 2;
            if (center < regionTop - 0.5 * pitch || center > regionBottom + 0.5 * pitch) return false;
            // A row crossed by another line's precise box is that line's row: never offered to the group.
            return !others.Any(box => center >= (double)box.Y * height && center <= (double)(box.Y + box.Height) * height &&
                Math.Min(row.Right, (double)(box.X + box.Width) * width) > Math.Max(row.Left, (double)box.X * width));
        }).ToList();
        if (candidates.Count == 0) return null;
        var centers = candidates.Select(row => (row.Top + row.Bottom) / 2).ToArray();
        var residuals = Residuals(centers, pitch);
        // Blank lines between printed rows (whole pitches without ink) also make the even split drift.
        var blanks = 0;
        for (var index = 1; index < centers.Length; index++) blanks += Math.Max(0, (int)Math.Round((centers[index] - centers[index - 1]) / pitch) - 1);
        var printed = candidates.Select((row, index) =>
        {
            var center = (row.Top + row.Bottom) / 2;
            return new Printed(row, center, center >= regionTop && center <= regionBottom, residuals[index]);
        }).ToArray();

        var logical = new Logical[count];
        for (var row = 0; row < count; row++)
        {
            var pieces = Enumerable.Range(0, group.Count).Where(index => rowOf[index] == row).Select(index => lines[group.Start + index]).ToArray();
            logical[row] = new Logical(regionTop + share * (row + 0.5),
                pieces.Any(line => ReceiptEvidence.Read(line.Text).Any(token => token.Form == "money")),
                pieces.Any(line => QuantityDetail().IsMatch(line.Text)),
                pieces.All(line => line.Role == AiLayoutRole.TableHeader));
        }
        // The amount column (right fifth of the region) is a cue only for a region as wide as a printed row: in a single cell (a
        // price box of its own) the right fifth is a sliver that thin digits may not reach, and a missing cue would break a tie.
        var amountCue = right - left >= MinAmountCueWidthPitch * pitch;
        var alignment = new Alignment(logical, printed, Math.Max(pitch, share), blanks,
            TopAtEdge: regionTop <= 0.5 * share, BottomAtEdge: regionBottom >= height - 0.5 * share, amountCue);
        var assignments = alignment.Solve();
        if (assignments is null) return null;

        var boxes = new AiBoundingBox?[count];
        for (var row = 0; row < count; row++)
        {
            if (assignments[row] is not { } span) continue;
            var rows = printed.Skip(span.Start).Take(span.Length).ToArray();
            if (rows.Any(item => !Boxable(item, pitch))) continue;
            boxes[row] = BoxOf(rows.Select(item => item.Row).ToArray(), pitch, width, height);
        }
        if (boxes.All(box => box is null)) return null;

        // The box the transcriber gave is kept as RawBbox (ADR-36): the refined box never hides the model's own estimate.
        var result = new AiLayoutLine[group.Count];
        for (var index = 0; index < group.Count; index++)
        {
            var line = lines[group.Start + index];
            result[index] = boxes[rowOf[index]] is { } box
                ? line with { Bbox = box, Quality = AiBoxQuality.Refined, RawBbox = line.RawBbox ?? line.Bbox }
                : line;
        }
        return result;
    }

    /// <summary>
    /// A printed row an axis-aligned Refined box can stand for: on the local pitch grid of its neighbours, detected with
    /// confidence (not on paper curled beyond ±3°), and not so tilted that its own ink drifts across most of a pitch (the box
    /// would then hold half of a neighbouring row).
    /// </summary>
    private static bool Boxable(Printed printed, double pitch)
        => printed.Residual < MaxResidualPitch && printed.Row.Confidence >= MinRowConfidence &&
            Math.Abs(Math.Tan(printed.Row.AngleDegrees * Math.PI / 180)) * (printed.Row.Right - printed.Row.Left) <= MaxDriftPitch * pitch;

    /// <summary>
    /// Distance (in pitches) of each printed row from the straight pitch line fitted through its neighbours (up to four on each
    /// side, the row itself left out). Blank lines between rows are whole pitches of the grid. Zero when there is no neighbour.
    /// </summary>
    private static double[] Residuals(double[] centers, double pitch)
    {
        var grid = new double[centers.Length];
        for (var index = 1; index < centers.Length; index++)
            grid[index] = grid[index - 1] + Math.Max(1, Math.Round((centers[index] - centers[index - 1]) / pitch));
        var residuals = new double[centers.Length];
        for (var index = 0; index < centers.Length; index++)
        {
            var neighbours = Enumerable.Range(Math.Max(0, index - 4), Math.Min(centers.Length, index + 5) - Math.Max(0, index - 4))
                .Where(other => other != index).ToArray();
            if (neighbours.Length == 0) continue;
            double predicted;
            if (neighbours.Length == 1) predicted = centers[neighbours[0]] + (grid[index] - grid[neighbours[0]]) * pitch;
            else
            {
                var (mx, my) = (neighbours.Average(other => grid[other]), neighbours.Average(other => centers[other]));
                var sxx = neighbours.Sum(other => (grid[other] - mx) * (grid[other] - mx));
                var slope = sxx <= 0 ? pitch : neighbours.Sum(other => (grid[other] - mx) * (centers[other] - my)) / sxx;
                predicted = my + slope * (grid[index] - mx);
            }
            residuals[index] = Math.Abs(centers[index] - predicted) / pitch;
        }
        return residuals;
    }

    /// <summary>
    /// The axis-aligned box of printed rows: their ink extent, and their band at the row centre widened by the tilt across the
    /// row (at most a quarter pitch on each side, so that neighbouring rows never become one row).
    /// </summary>
    private static AiBoundingBox BoxOf(PrintedRow[] rows, double pitch, int width, int height)
    {
        var padding = Math.Max(1, Math.Round(pitch * 0.03));
        var x0 = Math.Max(0, rows.Min(row => row.Left) - padding);
        var x1 = Math.Min(width, rows.Max(row => row.Right) + padding);
        var y0 = Math.Max(0, rows.Min(row => row.Top - Tilt(row)) - padding);
        var y1 = Math.Min(height, rows.Max(row => row.Bottom + Tilt(row)) + padding);
        return new AiBoundingBox(Math.Round((decimal)(x0 / width), 6), Math.Round((decimal)(y0 / height), 6),
            Math.Round((decimal)((x1 - x0) / width), 6), Math.Round((decimal)((y1 - y0) / height), 6));

        double Tilt(PrintedRow row) => Math.Min(Math.Abs(Math.Tan(row.AngleDegrees * Math.PI / 180)) * (row.Right - row.Left) / 2, 0.25 * pitch);
    }

    /// <summary>Printed rows [Start, Start + Length) assigned to a logical row.</summary>
    internal readonly record struct Span(int Start, int Length);

    /// <summary>
    /// Ordered alignment of logical rows to printed rows with forward and backward costs, so that the best complete alignment
    /// through each possible assignment of each logical row is known (its max-marginal).
    /// </summary>
    private sealed class Alignment(Logical[] logical, Printed[] printed, double pitch, int blanks, bool TopAtEdge, bool BottomAtEdge,
        bool AmountCue)
    {
        private const int MaxSpan = 3;
        private readonly int rows = logical.Length;
        private readonly int count = printed.Length;
        /// <summary>
        /// How far a logical row may lie from its even-split estimate: every extra or missing row, every blank line and one more
        /// pitch and a half for the region edges. Generous on purpose: a bound that excluded the true assignment would make a
        /// wrong one look certain.
        /// </summary>
        private readonly double window = (Math.Abs(printed.Length - logical.Length) + blanks + 1.5) * pitch;

        /// <summary>The certain assignment of each logical row (null = not certain or no printed row), or null when nothing aligns.</summary>
        public Span?[]? Solve()
        {
            var forward = Fill(double.PositiveInfinity);
            var backward = Fill(double.PositiveInfinity);
            forward[0, 0] = 0;
            for (var i = 0; i <= rows; i++)
                for (var j = 0; j <= count; j++)
                    if (!double.IsPositiveInfinity(forward[i, j]))
                        foreach (var (ni, nj, cost, _) in Moves(i, j))
                            forward[ni, nj] = Math.Min(forward[ni, nj], forward[i, j] + cost);
            backward[rows, count] = 0;
            for (var i = rows; i >= 0; i--)
                for (var j = count; j >= 0; j--)
                    foreach (var (ni, nj, cost, _) in Moves(i, j))
                        backward[i, j] = Math.Min(backward[i, j], cost + backward[ni, nj]);
            var total = forward[rows, count];
            if (double.IsPositiveInfinity(total)) return null;

            var result = new Span?[rows];
            for (var i = 0; i < rows; i++)
            {
                // Best complete alignment through each assignment of row i (Length 0 = no printed row).
                var best = new Dictionary<Span, double>();
                for (var j = 0; j <= count; j++)
                {
                    if (double.IsPositiveInfinity(forward[i, j])) continue;
                    foreach (var (ni, nj, cost, span) in Moves(i, j))
                    {
                        if (ni != i + 1) continue;
                        var through = forward[i, j] + cost + backward[ni, nj];
                        var key = span.Length == 0 ? new Span(-1, 0) : span;
                        if (!best.TryGetValue(key, out var known) || through < known) best[key] = through;
                    }
                }
                var ordered = best.OrderBy(pair => pair.Value).ThenBy(pair => pair.Key.Start).ThenBy(pair => pair.Key.Length).ToArray();
                if (ordered.Length == 0 || ordered[0].Key.Length == 0) continue;
                var second = ordered.Length > 1 ? ordered[1].Value : double.PositiveInfinity;
                if (second - ordered[0].Value >= UniquenessMargin) result[i] = ordered[0].Key;
            }
            return result;
        }

        private double[,] Fill(double value)
        {
            var table = new double[rows + 1, count + 1];
            for (var i = 0; i <= rows; i++) for (var j = 0; j <= count; j++) table[i, j] = value;
            return table;
        }

        /// <summary>Moves from state (i logical rows, j printed rows consumed): skip a printed row, miss a logical row, or match.</summary>
        private IEnumerable<(int I, int J, double Cost, Span Span)> Moves(int i, int j)
        {
            if (j < count)
            {
                var row = printed[j];
                yield return (i, j + 1, row.Inside ? SkipCost + (AmountCue && row.Row.AmountColumnInk ? SkipPricedRowCost : 0) : SkipMarginRowCost,
                    default);
            }
            if (i >= rows) yield break;
            yield return (i + 1, j, (j == 0 && TopAtEdge) || (j == count && BottomAtEdge) ? MissAtEdgeCost : MissInsideCost, new Span(j, 0));
            var line = logical[i];
            for (var length = 1; length <= (line.Header ? 1 : MaxSpan) && j + length <= count; length++)
            {
                if (length > 1 && printed[j + length - 1].Center - printed[j + length - 2].Center > MaxSpanStepPitch * pitch) break;
                var center = (printed[j].Center + printed[j + length - 1].Center) / 2;
                if (Math.Abs(center - line.Estimate) > window) continue;
                var cost = length switch { 1 => 0, 2 => TwoRowCost, _ => ThreeRowCost };
                if (length > 1 && line.QuantityDetail) cost -= QuantityDetailDiscount;
                var ink = false;
                for (var k = j; k < j + length; k++)
                {
                    ink |= printed[k].Row.AmountColumnInk;
                    if (!printed[k].Inside) cost += OutsideRegionMatchCost;
                    cost += ResidualWeight * Math.Clamp(printed[k].Residual - ResidualNoise, 0, 1);
                }
                if (AmountCue && line.Amount && !ink) cost += AmountWithoutInkCost;
                yield return (i + 1, j + length, cost, new Span(j, length));
            }
        }
    }
}

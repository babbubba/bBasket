using System.Text.RegularExpressions;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Imaging;
using SkiaSharp;

namespace bBasket.Infrastructure.Extraction;

/// <summary>
/// Deterministic refinement of Estimated layout boxes against the printed rows of the image actually sent to the transcriber
/// (rule spatial-v4, GEO G1 after the integrity review). Contract: returns a layout with the same lines in the same order and the
/// same text; a line may only change from Estimated to Refined, and only when its printed row is certain. Detected boxes and
/// lines without a box are never touched. A line whose box changes keeps the transcriber's box as <see cref="AiLayoutLine.RawBbox"/>
/// (unchanged lines keep RawBbox null: their box is the raw one). Coordinates are normalized to the given image.
/// <para>
/// A group is a run of contiguous Estimated lines sharing one region (same left edge and width, same share height, each line
/// starting where the previous one ends): the even split of one region by <see cref="ReceiptLayoutReader"/>. Consecutive lines
/// with the same box are pieces of one printed row (the reader gives a lone «x» the share of its row) and count as one logical row.
/// The printed rows come from <see cref="ReceiptRowDetector"/> (local angle, fused rows split, QR and logos out).
/// </para>
/// <para>
/// The region the transcriber drew is not trusted for position: candidates are the printed rows up to 1.5 pitch beyond both of
/// its edges, all at the same cost to leave unread, except rows another line's precise box already holds. A whole-pitch hole
/// between two candidates with ink in it is a printed row the detector missed: a line may stand on it (never Refined there).
/// The logical rows are aligned to the candidates in order (dynamic programming). Allowed: one logical row on one printed row;
/// one logical row on two or three consecutive printed rows (a description and its quantity detail); a printed row nobody read;
/// a logical row without a printed row (cheap only for a row cut by the edge of the image, with ink touching that edge).
/// Costs are deterministic cues only: a printed amount should have ink in the amount column of a region as wide as a row; a
/// quantity detail («6 x 0,23») makes a two-row line likely only when the line also has a description and the other row has no
/// amount ink; an unread row with an amount is suspicious; a row off the local pitch grid is not a clean row.
/// </para>
/// <para>
/// Integrity (declared uncertainty is always preferred to precise-but-wrong: a wrong Refined box tightens the spatial tolerance
/// from 0.50 to 0.10 and could attest a neighbour's amount). A logical row becomes Refined only when all of these hold:
/// <list type="bullet">
/// <item>the best alignment of its group uses no logical row without a printed row (except at a cut edge) and no missed row: a
/// count the detector cannot explain means it missed or fused rows here, and nothing in the group is certain;</item>
/// <item>the rows the group uses are delimited on both sides by at least a pitch of blank paper, the image edge, or a row
/// another precise box holds: otherwise the whole group could be one row higher or lower, and position never decides;</item>
/// <item>its assignment beats every other assignment of that row (over all complete alignments) by a clear margin;</item>
/// <item>every printed row it covers lies within 0.35 pitch of the local pitch model, was detected with confidence (not curled
/// beyond ±3°, not half of a possible double-height row), and drifts by at most a quarter pitch across the whole image width
/// (boxes of other columns on the same printed row are compared with it);</item>
/// <item>no other group claims the same printed row in an overlapping column (one printed row, one owner).</item>
/// </list>
/// A region of a single logical row (a per-line estimate, as JSON transcribers give) moves onto the printed row it lies within
/// 0.35 pitch of, keeping the Estimated quality, and becomes Refined only when that row is the only one within 1.5 pitch and
/// is delimited. Every other line keeps its box unchanged.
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
    /// <summary>A line on a hole with ink (a row the detector missed): possible, never certain.</summary>
    private const double HoleMatchCost = 0.1;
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
    /// <summary>Lowest detector confidence of a row a box may be refined on (0 = curled paper, 0.1 = half of a double row).</summary>
    private const double MinRowConfidence = 0.15;
    /// <summary>
    /// Largest vertical drift of a row across the whole image width (tilt x width), in pitches, for an axis-aligned Refined box:
    /// a box in another column of the same printed row then lies at most a quarter pitch higher or lower.
    /// </summary>
    internal const double MaxPageDriftPitch = 0.25;
    /// <summary>Narrowest region (in pitches) whose amount column is a cue: a printed row, not a single price cell.</summary>
    private const double MinAmountCueWidthPitch = 6;
    /// <summary>Candidates lie up to this many pitches beyond the edges of the region the transcriber drew.</summary>
    private const double WindowPitch = 1.5;
    /// <summary>A single-line estimate moves onto a printed row only when it lies this close to it (the next row is then far).</summary>
    private const double MaxSingleShiftPitch = 0.35;
    /// <summary>Blank paper of at least this many pitches between two row centres is one or more empty lines.</summary>
    private const double BlankLinePitch = 1.5;

    /// <summary>
    /// A quantity or weight detail: «6 x 0,23», «n. 2 X 1,29», «0,574 kg x 1,99». Spaces around the sign are required, so a
    /// product name such as «ACQUA 3X0,33L» is not a detail; amounts inside a detail are unit prices, not the row's amount.
    /// </summary>
    [GeneratedRegex(@"(?<![\p{L}\d])(?:n\.?\s*)?\d{1,4}(?:[.,]\d{1,3})?(?:\s*(?:kg|KG|Kg|g|G|pz|PZ|nr|NR)\.?)?\s+[xX×*]\s+\d{1,5}[.,]\d{2,3}(?:\s*(?:EUR|€)?\s*/\s*\p{L}{1,3})?(?![\d\p{L}])",
        RegexOptions.CultureInvariant)]
    private static partial Regex QuantityDetail();

    [GeneratedRegex(@"\p{L}{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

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
        var results = new List<GroupResult>();
        foreach (var group in groups)
            if (RefineGroup(gray, layout.Lines, group) is { } result) results.Add(result);

        // One printed row, one owner: two groups in overlapping columns that claim the same printed row cannot both be right,
        // and either may be shifted as a whole. Both keep their Estimated boxes.
        var contested = new HashSet<GroupResult>();
        for (var a = 0; a < results.Count; a++)
            for (var b = a + 1; b < results.Count; b++)
                if (Overlaps(results[a].Columns, results[b].Columns) &&
                    results[a].Claims.Any(x => results[b].Claims.Any(y => SameRow(x, y))))
                    contested.UnionWith([results[a], results[b]]);

        var lines = layout.Lines.ToList();
        var changed = false;
        foreach (var result in results)
        {
            for (var index = 0; index < result.Group.Count; index++)
            {
                var original = layout.Lines[result.Group.Start + index];
                var refined = result.Lines[index];
                if (contested.Contains(result) && refined.Quality == AiBoxQuality.Refined) refined = original;
                if (ReferenceEquals(refined, original)) continue;
                lines[result.Group.Start + index] = refined;
                changed = true;
            }
        }
        return changed ? layout with { Lines = lines } : layout;

        static bool Overlaps((double Left, double Right) a, (double Left, double Right) b) => Math.Min(a.Right, b.Right) > Math.Max(a.Left, b.Left);
        static bool SameRow((double Top, double Bottom) a, (double Top, double Bottom) b)
            => Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top) >= Math.Min(a.Bottom - a.Top, b.Bottom - b.Top) / 2;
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

    /// <summary>A group's lines after refinement, its column (pixels) and the printed rows (pixels) its Refined lines claim.</summary>
    private sealed record GroupResult(Group Group, AiLayoutLine[] Lines, (double Left, double Right) Columns,
        IReadOnlyList<(double Top, double Bottom)> Claims);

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

    /// <summary>
    /// A logical row of the group: its estimated centre and the cues read from its text. Amount: a money amount outside any
    /// quantity detail. Detail: a quantity detail next to a description (a detail alone is a row of its own, never a reason
    /// for a line to cover two rows).
    /// </summary>
    private sealed record Logical(double Estimate, bool Amount, bool Detail, bool Header);

    /// <summary>
    /// A candidate of the alignment: a detected printed row (Row set) or a hole with ink where the detector missed a row (Row
    /// null). Residual: distance from the local pitch grid, in pitches.
    /// </summary>
    private sealed record Printed(PrintedRow? Row, double Center, double Residual)
    {
        public bool Hole => Row is null;
        public bool Ink => Row?.AmountColumnInk ?? false;
    }

    /// <summary>
    /// Where the image region of a group sits and how the detector saw it. PageAngle: the local angle of the printed row at a
    /// height, measured across the whole image width (a narrow column cannot measure it), or null when no row is there.
    /// </summary>
    private sealed record Region(GrayImage Gray, int Left, int Right, double Pitch, Func<double, double?> PageAngle);

    private static GroupResult? RefineGroup(GrayImage gray, IReadOnlyList<AiLayoutLine> lines, Group group)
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

        // The detector sees several rows of context above and below: its glyph statistics do not depend on a short group, and
        // the rows beyond the candidate window tell whether the group is delimited.
        var context = 5 * Math.Max(share, 8);
        var top = Math.Max(0, (int)Math.Floor(regionTop - context));
        var bottom = Math.Min(height, (int)Math.Ceiling(regionBottom + context));
        var model = ReceiptRowDetector.Detect(gray, new PixelRect(left, top, right - left, bottom - top));
        var pitch = model.Pitch is var detected && detected >= 0.5 * share && detected <= 2 * share ? detected : share;
        // The tilt that matters is the page's: boxes of other columns on the same printed row are compared with this one.
        var page = right - left >= 0.9 * width ? model : ReceiptRowDetector.Detect(gray, new PixelRect(0, top, width, bottom - top));
        double? PageAngle(double y) => page.Rows.Where(row => Math.Abs(Center(row) - y) <= 0.5 * pitch)
            .OrderBy(row => Math.Abs(Center(row) - y)).Select(row => (double?)row.AngleDegrees).FirstOrDefault();
        var region = new Region(gray, left, right, pitch, PageAngle);
        var others = lines.Where((line, index) => (index < group.Start || index >= group.Start + group.Count) &&
            line.Quality != AiBoxQuality.Estimated && line.Bbox is { Height: > 0 }).Select(line => line.Bbox!).ToArray();
        // A row crossed by another line's precise box is that line's row: never offered to the group.
        bool Owned(PrintedRow row)
        {
            var center = (row.Top + row.Bottom) / 2;
            return others.Any(box => center >= (double)box.Y * height && center <= (double)(box.Y + box.Height) * height &&
                Math.Min(row.Right, (double)(box.X + box.Width) * width) > Math.Max(row.Left, (double)box.X * width));
        }
        var all = model.Rows.OrderBy(row => row.Top + row.Bottom).ToArray();
        var (windowTop, windowBottom) = (regionTop - WindowPitch * pitch, regionBottom + WindowPitch * pitch);
        var candidates = Candidates(region, model, all, Owned, (windowTop, windowBottom), (regionTop, regionBottom));
        if (candidates.Count(item => !item.Hole) == 0) return null;

        var logical = new Logical[count];
        for (var row = 0; row < count; row++)
        {
            var pieces = Enumerable.Range(0, group.Count).Where(index => rowOf[index] == row).Select(index => lines[group.Start + index]).ToArray();
            logical[row] = new Logical(regionTop + share * (row + 0.5),
                pieces.Any(line => ReceiptEvidence.Read(QuantityDetail().Replace(line.Text, " ")).Any(token => token.Form == "money")),
                pieces.Any(line => QuantityDetail().IsMatch(line.Text) && Word().IsMatch(QuantityDetail().Replace(line.Text, " "))),
                pieces.All(line => line.Role == AiLayoutRole.TableHeader));
        }

        var columns = ((double)left, (double)right);
        if (count == 1) return Single(region, lines, group, logical[0], candidates, all, Owned, columns);

        // The amount column (right fifth of the region) is a cue only for a region as wide as a printed row: in a single cell (a
        // price box of its own) the right fifth is a sliver that thin digits may not reach, and a missing cue would break a tie.
        var amountCue = right - left >= MinAmountCueWidthPitch * pitch;
        var holes = candidates.Count(item => item.Hole);
        var blanks = 0;
        for (var index = 1; index < candidates.Count; index++)
            blanks += Math.Max(0, (int)Math.Round((candidates[index].Center - candidates[index - 1].Center) / pitch) - 1);
        var topCut = windowTop <= 0 && CutInk(region, atTop: true);
        var bottomCut = windowBottom >= height && CutInk(region, atTop: false);
        var alignment = new Alignment(logical, [.. candidates], pitch, blanks + holes, topCut, bottomCut, amountCue);
        if (alignment.Solve() is not { } solution) return null;

        // A logical row without a printed row (other than a row cut by the edge) or on a row the detector missed: the detector
        // and the transcriber disagree on the count here, so no row of the group is certain.
        if (solution.Path.Any(span => span.Length == 0 && !span.AtCutEdge) || solution.Path.Any(span => span.Length > 0 && candidates[span.Start].Hole))
            return null;
        var used = solution.Path.Where(span => span.Length > 0).ToArray();
        if (used.Length == 0) return null;
        var firstRow = candidates[used[0].Start].Row!;
        var lastRow = candidates[used[^1].Start + used[^1].Length - 1].Row!;
        var delimited = Delimited(region, all, firstRow, above: true, solution.Path.Any(span => span.Length == 0 && span.AtCutEdge && span.Start == 0), Owned) &&
            Delimited(region, all, lastRow, above: false, solution.Path.Any(span => span.Length == 0 && span.AtCutEdge && span.Start == candidates.Count), Owned);
        if (!delimited) return null;

        var boxes = new AiBoundingBox?[count];
        var claims = new List<(double Top, double Bottom)>();
        for (var row = 0; row < count; row++)
        {
            if (solution.Certain[row] is not { } span) continue;
            var rows = candidates.Skip(span.Start).Take(span.Length).ToArray();
            if (rows.Any(item => item.Hole || !Boxable(region, item))) continue;
            var printed = rows.Select(item => item.Row!).ToArray();
            boxes[row] = BoxOf(printed, pitch, width, height);
            claims.AddRange(printed.Select(item => (item.Top, item.Bottom)));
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
        return new GroupResult(group, result, columns, claims);
    }

    private static double Center(PrintedRow row) => (row.Top + row.Bottom) / 2;

    /// <summary>
    /// The candidates in order: the rows within the window that no precise box holds and that belong to a block the region
    /// overlaps, plus a hole for every whole pitch of a gap between two of them that has ink in it (a row the detector missed).
    /// A block is a run of rows without blank paper between them: a blank line (a gap of whole pitches without ink), a dropped
    /// band (QR, logo) or a row another precise box holds ends it. Rows of a block the region does not overlap are beyond a
    /// delimiter the region did not cross: they are not its rows, however near.
    /// </summary>
    private static List<Printed> Candidates(Region region, PrintedRowModel model, PrintedRow[] all, Func<PrintedRow, bool> owned,
        (double Top, double Bottom) window, (double Top, double Bottom) declared)
    {
        var pitch = region.Pitch;
        var block = new int[all.Length];
        var holes = new List<double>[all.Length];
        for (var index = 0; index < all.Length; index++)
        {
            holes[index] = [];
            if (index == 0) continue;
            var (above, row) = (all[index - 1], all[index]);
            var steps = (int)Math.Round((Center(row) - Center(above)) / pitch);
            var dropped = !model.Gaps.Any(gap => gap.AboveRow == above.Index) && steps >= 2;
            if (!dropped && Center(above) >= window.Top - pitch && Center(row) <= window.Bottom + pitch)
                for (var step = 1; step < steps; step++)
                {
                    var center = Center(above) + (Center(row) - Center(above)) * step / steps;
                    if (HasInk(region, center - 0.3 * pitch, center + 0.3 * pitch)) holes[index].Add(center);
                }
            var blank = steps >= 2 && holes[index].Count == 0;
            block[index] = block[index - 1] + (owned(row) || owned(above) || dropped || blank ? 1 : 0);
        }
        var overlapped = Enumerable.Range(0, all.Length)
            .Where(index => !owned(all[index]) && Center(all[index]) >= declared.Top && Center(all[index]) <= declared.Bottom)
            .Select(index => block[index]).ToHashSet();
        var chosen = Enumerable.Range(0, all.Length).Where(index => !owned(all[index]) && overlapped.Contains(block[index]) &&
            Center(all[index]) >= window.Top && Center(all[index]) <= window.Bottom).ToArray();
        var residuals = Residuals(chosen.Select(index => Center(all[index])).ToArray(), pitch);
        var result = new List<Printed>();
        for (var k = 0; k < chosen.Length; k++)
        {
            // Holes only between two rows of the same block, both candidates.
            if (k > 0 && block[chosen[k - 1]] == block[chosen[k]])
                for (var index = chosen[k - 1] + 1; index <= chosen[k]; index++)
                    result.AddRange(holes[index].Select(center => new Printed(null, center, 0)));
            result.Add(new Printed(all[chosen[k]], Center(all[chosen[k]]), residuals[k]));
        }
        return result;
    }

    /// <summary>
    /// The rows a group uses end at <paramref name="row"/> on one side: is the paper beyond it blank for a pitch (no ink at all
    /// up to the next row), or is the next row held by another precise box, or is the row the edge of the image with nothing
    /// cut there? Rows the detector missed count as ink.
    /// </summary>
    private static bool Delimited(Region region, PrintedRow[] all, PrintedRow row, bool above, bool cutRowRead, Func<PrintedRow, bool> owned)
    {
        if (cutRowRead) return true;
        var pitch = region.Pitch;
        var at = Array.IndexOf(all, row);
        var neighbour = above ? (at > 0 ? all[at - 1] : null) : (at + 1 < all.Length ? all[at + 1] : null);
        var edge = above ? row.Top : row.Bottom;
        var sign = above ? -1 : 1;
        if (neighbour is not null && owned(neighbour))
        {
            // Held by another precise box: the paper between the two rows must be blank.
            var near = above ? neighbour.Bottom : neighbour.Top;
            return !HasInk(region, Math.Min(edge, near) + 0.15 * pitch, Math.Max(edge, near) - 0.15 * pitch);
        }
        if (neighbour is not null && Math.Abs(Center(neighbour) - Center(row)) < (BlankLinePitch + 0.25) * pitch) return false;
        var (from, to) = (edge + sign * 0.25 * pitch, edge + sign * 1.0 * pitch);
        var limit = above ? 0 : region.Gray.Height;
        if (above ? to < limit : to > limit)
        {
            // Less than a pitch of paper before the edge of the image: blank only when no ink touches the edge (no row cut there).
            if (CutInk(region, above)) return false;
            to = limit;
        }
        return !HasInk(region, Math.Min(from, to), Math.Max(from, to));
    }

    /// <summary>
    /// A region of one logical row: it moves onto the printed row it lies within 0.35 pitch of and keeps its Estimated quality;
    /// Refined only when that row is the only candidate within 1.5 pitch, delimited on both sides and boxable.
    /// </summary>
    private static GroupResult? Single(Region region, IReadOnlyList<AiLayoutLine> lines, Group group, Logical line, List<Printed> candidates,
        PrintedRow[] all, Func<PrintedRow, bool> owned, (double Left, double Right) columns)
    {
        var (gray, pitch) = (region.Gray, region.Pitch);
        var real = candidates.Where(item => !item.Hole).ToArray();
        var nearest = real.MinBy(item => Math.Abs(item.Center - line.Estimate))!;
        if (Math.Abs(nearest.Center - line.Estimate) > MaxSingleShiftPitch * pitch) return null;
        var row = nearest.Row!;
        var box = BoxOf([row], pitch, gray.Width, gray.Height);
        var isolated = candidates.Count == 1 && Boxable(region, nearest) &&
            Delimited(region, all, row, above: true, cutRowRead: false, owned) && Delimited(region, all, row, above: false, cutRowRead: false, owned);
        var quality = isolated ? AiBoxQuality.Refined : AiBoxQuality.Estimated;
        var result = new AiLayoutLine[group.Count];
        for (var index = 0; index < group.Count; index++)
        {
            var original = lines[group.Start + index];
            result[index] = original with { Bbox = box, Quality = quality, RawBbox = original.RawBbox ?? original.Bbox };
        }
        return new GroupResult(group, result, columns, isolated ? [(row.Top, row.Bottom)] : []);
    }

    /// <summary>
    /// A printed row an axis-aligned Refined box can stand for: on the local pitch grid of its neighbours, detected with
    /// confidence (not on paper curled beyond ±3°, not a piece of a possible double-height row), and so little tilted, in its
    /// column and across the page, that over the whole image width it drifts by at most a quarter pitch (a box of another
    /// column of the same printed row is then still on this row, never on the next one).
    /// </summary>
    private static bool Boxable(Region region, Printed printed)
    {
        if (printed.Row is not { } row || printed.Residual >= MaxResidualPitch || row.Confidence < MinRowConfidence) return false;
        if (region.PageAngle(printed.Center) is not { } page) return false;
        var tilt = Math.Max(Math.Abs(Math.Tan(row.AngleDegrees * Math.PI / 180)), Math.Abs(Math.Tan(page * Math.PI / 180)));
        return tilt * region.Gray.Width <= MaxPageDriftPitch * region.Pitch;
    }

    /// <summary>
    /// Ink in the horizontal band [<paramref name="from"/>, <paramref name="to"/>) of the region's columns: pixels clearly darker
    /// (below 60 %) than the paper around them (the bright end of a band twice as tall), at least a few glyph strokes' worth.
    /// </summary>
    private static bool HasInk(Region region, double from, double to)
    {
        var gray = region.Gray;
        var y0 = Math.Clamp((int)Math.Ceiling(from), 0, gray.Height);
        var y1 = Math.Clamp((int)Math.Floor(to), y0, gray.Height);
        if (y1 <= y0) return false;
        var margin = (y1 - y0) / 2 + 2;
        var paper = Bright(gray, region.Left, region.Right, Math.Max(0, y0 - margin), Math.Min(gray.Height, y1 + margin));
        var threshold = 0.6 * paper;
        var dark = 0;
        for (var y = y0; y < y1; y++)
            for (var x = region.Left; x < region.Right; x++)
                if (gray[x, y] < threshold) dark++;
        return dark >= Math.Max(6, 0.01 * region.Pitch * region.Pitch);
    }

    /// <summary>Ink touching the top (or bottom) edge of the image in the region's columns: a printed row cut by the tile.</summary>
    private static bool CutInk(Region region, bool atTop)
    {
        var gray = region.Gray;
        var depth = Math.Min(gray.Height, 2);
        var (y0, y1) = atTop ? (0, depth) : (gray.Height - depth, gray.Height);
        var paper = Bright(gray, region.Left, region.Right, atTop ? 0 : Math.Max(0, gray.Height - (int)(2 * region.Pitch)),
            atTop ? Math.Min(gray.Height, (int)(2 * region.Pitch)) : gray.Height);
        var dark = 0;
        for (var y = y0; y < y1; y++)
            for (var x = region.Left; x < region.Right; x++)
                if (gray[x, y] < 0.6 * paper) dark++;
        return dark >= 3;
    }

    /// <summary>The 90th percentile of the luminance in a rectangle: the paper.</summary>
    private static double Bright(GrayImage gray, int x0, int x1, int y0, int y1)
    {
        var histogram = new long[256];
        long total = 0;
        for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
            {
                histogram[gray[x, y]]++;
                total++;
            }
        if (total == 0) return 255;
        long seen = 0;
        for (var level = 0; level < 256; level++)
        {
            seen += histogram[level];
            if (seen >= 0.9 * total) return Math.Max(level, 1);
        }
        return 255;
    }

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

    /// <summary>
    /// Candidates [Start, Start + Length) assigned to a logical row; Length 0 = no candidate (Start = where it would be), AtCutEdge
    /// when that is a row cut by the edge of the image.
    /// </summary>
    internal readonly record struct Span(int Start, int Length, bool AtCutEdge = false);

    /// <summary>The best complete alignment (one span per logical row) and, per logical row, its assignment when certain.</summary>
    private sealed record Solution(Span[] Path, Span?[] Certain);

    /// <summary>
    /// Ordered alignment of logical rows to candidates with forward and backward costs, so that the best complete alignment
    /// through each possible assignment of each logical row is known (its max-marginal).
    /// </summary>
    private sealed class Alignment(Logical[] logical, Printed[] printed, double pitch, int blanks, bool TopCut, bool BottomCut,
        bool AmountCue)
    {
        private const int MaxSpan = 3;
        private const double Tie = 1e-9;
        private readonly int rows = logical.Length;
        private readonly int count = printed.Length;
        /// <summary>
        /// How far a logical row may lie from its even-split estimate: every extra or missing row, every blank line, the window
        /// beyond the region edges and half a pitch more. Generous on purpose: a bound that excluded the true assignment would
        /// make a wrong one look certain.
        /// </summary>
        private readonly double window = (Math.Abs(printed.Length - logical.Length) + blanks + WindowPitch + 0.5) * pitch;

        public Solution? Solve()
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

            // The best alignment itself (deterministic: the first optimal move in move order).
            var path = new List<Span>();
            for (int i = 0, j = 0; i < rows || j < count;)
            {
                var (ni, nj, _, span) = Moves(i, j).First(move => Math.Abs(forward[i, j] + move.Cost + backward[move.I, move.J] - total) <= Tie);
                if (ni == i + 1) path.Add(span);
                (i, j) = (ni, nj);
            }

            var certain = new Span?[rows];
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
                if (second - ordered[0].Value >= UniquenessMargin) certain[i] = ordered[0].Key;
            }
            return new Solution([.. path], certain);
        }

        private double[,] Fill(double value)
        {
            var table = new double[rows + 1, count + 1];
            for (var i = 0; i <= rows; i++) for (var j = 0; j <= count; j++) table[i, j] = value;
            return table;
        }

        /// <summary>Moves from state (i logical rows, j candidates consumed): skip a candidate, miss a logical row, or match.</summary>
        private IEnumerable<(int I, int J, double Cost, Span Span)> Moves(int i, int j)
        {
            if (j < count)
            {
                // Every candidate costs the same to leave unread wherever it lies (the region is not trusted for position); a row
                // with amount ink, or a hole that may hide one, is more suspicious.
                var row = printed[j];
                yield return (i, j + 1, SkipCost + (AmountCue && (row.Ink || row.Hole) ? SkipPricedRowCost : 0), default);
            }
            if (i >= rows) yield break;
            var atCutEdge = (j == 0 && TopCut) || (j == count && BottomCut);
            yield return (i + 1, j, atCutEdge ? MissAtEdgeCost : MissInsideCost, new Span(j, 0, atCutEdge));
            var line = logical[i];
            if (j < count && printed[j].Hole)
            {
                if (Math.Abs(printed[j].Center - line.Estimate) <= window) yield return (i + 1, j + 1, HoleMatchCost, new Span(j, 1));
                yield break;
            }
            for (var length = 1; length <= (line.Header ? 1 : MaxSpan) && j + length <= count; length++)
            {
                if (printed[j + length - 1].Hole) break;
                if (length > 1 && printed[j + length - 1].Center - printed[j + length - 2].Center > MaxSpanStepPitch * pitch) break;
                var center = (printed[j].Center + printed[j + length - 1].Center) / 2;
                if (Math.Abs(center - line.Estimate) > window) continue;
                var cost = length switch { 1 => 0, 2 => TwoRowCost, _ => ThreeRowCost };
                var inked = 0;
                for (var k = j; k < j + length; k++)
                {
                    if (printed[k].Ink) inked++;
                    cost += ResidualWeight * Math.Clamp(printed[k].Residual - ResidualNoise, 0, 1);
                }
                // A quantity detail next to a description: the line likely covers its detail row too, but only when that row is
                // physically a detail row (no amount ink, in a region where the amount column is a cue).
                if (length > 1 && line.Detail && AmountCue && inked <= 1) cost -= QuantityDetailDiscount;
                if (AmountCue && line.Amount && inked == 0) cost += AmountWithoutInkCost;
                yield return (i + 1, j + length, cost, new Span(j, length));
            }
        }
    }
}

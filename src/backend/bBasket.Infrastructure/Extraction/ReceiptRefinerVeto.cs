using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Imaging;

namespace bBasket.Infrastructure.Extraction;

/// <summary>
/// Diagnostics only (never on the economic path): a group of layout lines, from <paramref name="FirstLine"/> for
/// <paramref name="Lines"/> lines, whose ink matched but that was kept Estimated, and why (<see cref="RefinerVetoReasons"/>).
/// <paramref name="DriftPixels"/>: drift of a row across the image width (tilt); <paramref name="Pitch"/>: the row pitch used.
/// </summary>
public sealed record RefinerVeto(int FirstLine, int Lines, string Reason, double? DriftPixels = null, double? Pitch = null);

public static class RefinerVetoReasons
{
    /// <summary>The page is tilted: a row drifts by more than a quarter of the row pitch across the image.</summary>
    public const string Tilt = "tilt";
    /// <summary>A multi-row group whose run of rows could sit one row higher or lower (an unoccupied adjacent ink row).</summary>
    public const string Undelimited = "undelimited";
    /// <summary>A single-row box in a run of printed rows of which one is read by no layout line.</summary>
    public const string UnreadRow = "unread-row";
    /// <summary>Two refined boxes of overlapping columns on the same printed row.</summary>
    public const string Contested = "contested";
    /// <summary>Detected boxes of a tilted image, kept in place as Estimated (GEO-INT A0): Lines is the line count of the tile.</summary>
    public const string TiltDetected = "tilt-detected";
    /// <summary>No printed row could be measured on the image (too little text): nothing can be proven.</summary>
    public const string Unmeasured = "unmeasured";
}

/// <summary>
/// GEO-INT PA: the fail-closed veto on the promotion to Refined (docs/execution/GEO-INT-PLAN.md §2 and §4). Refined means
/// "precision AND row identity proven"; the refiner's band matching proves only the precision. A group whose ink matched stays
/// Refined only when, on the image it was read on:
/// <list type="number">
/// <item>Tilt: the page slope, or the slope of the steep rows (curled paper), measured by <see cref="ReceiptRowDetector"/>,
/// makes a row drift by at most a quarter of the row pitch across the image width (two columns refined independently cannot then sit on neighbouring rows: R1/S1).</item>
/// <item>Multi-row group, delimitation (R3, S2): at each end of its rows there is blank paper for more than 1.5 pitches, the edge
/// of the image with no ink cut by it, or a printed row occupied by a line that is not an estimate (a Detected box, or a group
/// that stays Refined) in an overlapping column. An unoccupied ink row next to the group means it may sit one row off.</item>
/// <item>Single-row box, sequence (R3, S3): walking the printed rows of its column outward until blank paper, the image edge or
/// a row the edge cuts and no line reads, every row met is read by some other layout line (its box centre within half a pitch, overlapping
/// column). One unread full row invalidates the box.</item>
/// <item>Contested (S2): no two refined boxes of overlapping columns on one printed row.</item>
/// </list>
/// Printed rows are the text rows of <see cref="ReceiptRowDetector"/> that have ink in the column: paper edges, logos and QR codes
/// are not text rows and never count as an unread row. The rule uses only ink, row counts and box positions: never text,
/// amounts, regular expressions or roles.
/// </summary>
internal static class RefinerVetoRule
{
    private const double MaxDriftPitch = 0.25;
    private const double BlankPitch = 1.5;
    private const double ClaimPitch = 0.5;

    /// <summary>A group the refiner promoted: its first line index, line count and refined lines.</summary>
    internal sealed record Candidate(int Start, int Count, AiLayoutLine[] Lines);

    private sealed record Row(double Top, double Bottom)
    {
        public double Center => (Top + Bottom) / 2;
    }

    /// <summary>The first line index of every vetoed candidate. <paramref name="inkPixels"/>(left, right, top, bottom): ink pixels of a rectangle.</summary>
    public static HashSet<int> Apply(PrintedRowModel model, int width, int height, Func<int, int, int, int, int> inkPixels,
        IReadOnlyList<AiLayoutLine> original, IReadOnlyList<Candidate> candidates, List<RefinerVeto>? sink)
    {
        var vetoed = new HashSet<int>();
        void Veto(Candidate candidate, string reason, double? drift = null, double? pitch = null)
        {
            if (vetoed.Add(candidate.Start)) sink?.Add(new RefinerVeto(candidate.Start, candidate.Count, reason, drift, pitch));
        }
        if (model.Rows.Count == 0)
        {
            foreach (var candidate in candidates) Veto(candidate, RefinerVetoReasons.Unmeasured);
            return vetoed;
        }

        var owner = new Dictionary<int, Candidate>();
        foreach (var candidate in candidates)
            for (var index = candidate.Start; index < candidate.Start + candidate.Count; index++) owner[index] = candidate;
        var valid = new HashSet<Candidate>();
        var drift = Drift(model, width);
        foreach (var candidate in candidates)
        {
            var pitch = PitchOf(candidate);
            if (drift > MaxDriftPitch * pitch) Veto(candidate, RefinerVetoReasons.Tilt, Math.Round(drift, 2), Math.Round(pitch, 2));
            else valid.Add(candidate);
        }

        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var candidate in valid.OrderBy(item => item.Start).ToArray())
            {
                if (!valid.Contains(candidate)) continue;
                if (Rival(candidate) is { } rival)
                {
                    foreach (var item in new[] { candidate, rival })
                    {
                        valid.Remove(item);
                        Veto(item, RefinerVetoReasons.Contested, pitch: Math.Round(PitchOf(item), 2));
                    }
                    changed = true;
                    continue;
                }
                if (Walk(candidate) is not { } reason) continue;
                valid.Remove(candidate);
                Veto(candidate, reason, pitch: Math.Round(PitchOf(candidate), 2));
                changed = true;
            }
        }
        return vetoed;

        // Row pitch: the share of the declared region for a multi-row group, the measured pitch of the page for a single box.
        double PitchOf(Candidate candidate)
        {
            var share = (double)original[candidate.Start].Bbox!.Height * height;
            return MultiRow(candidate) || model.Pitch <= 0 ? share : model.Pitch;
        }

        (double Left, double Right) ColumnOf(Candidate candidate)
        {
            var box = original[candidate.Start].Bbox!;
            return ((double)box.X * width, (double)(box.X + box.Width) * width);
        }

        AiBoundingBox? CurrentBox(int index)
            => owner.TryGetValue(index, out var candidate) && valid.Contains(candidate)
                ? candidate.Lines[index - candidate.Start].Bbox : original[index].Bbox;

        bool Overlaps(AiBoundingBox box, (double Left, double Right) column)
            => Math.Min((double)(box.X + box.Width) * width, column.Right) > Math.Max((double)box.X * width, column.Left);

        double CenterOf(AiBoundingBox box) => (double)(box.Y + box.Height / 2) * height;

        // Another positioned line of an overlapping column reads this printed row; strict: only a line that is not an estimate.
        bool Claimed(Candidate candidate, double center, (double Left, double Right) column, double pitch, bool strict)
        {
            for (var index = 0; index < original.Count; index++)
            {
                if (index >= candidate.Start && index < candidate.Start + candidate.Count) continue;
                if (CurrentBox(index) is not { Width: > 0, Height: > 0 } box || !Overlaps(box, column)) continue;
                if (Math.Abs(CenterOf(box) - center) > ClaimPitch * pitch) continue;
                var refined = owner.TryGetValue(index, out var other) && valid.Contains(other);
                if (!strict || refined || original[index].Quality == AiBoxQuality.Detected) return true;
            }
            return false;
        }

        // Text rows of the page with ink in the column, at the column's centre (the row slope applied), in order.
        List<Row> RowsOf((double Left, double Right) column)
        {
            var middle = (column.Left + column.Right) / 2;
            var rows = new List<Row>();
            foreach (var row in model.Rows)
            {
                var shift = Math.Tan(row.AngleDegrees * Math.PI / 180) * (middle - (row.Left + row.Right) / 2);
                var (top, bottom) = (row.Top + shift, row.Bottom + shift);
                var glyph = Math.Max(1, bottom - top);
                var ink = inkPixels((int)Math.Floor(column.Left), (int)Math.Ceiling(column.Right), (int)Math.Floor(top), (int)Math.Ceiling(bottom));
                if (ink >= Math.Max(4, 0.15 * glyph * glyph)) rows.Add(new Row(top, bottom));
            }
            return [.. rows.OrderBy(row => row.Center)];
        }

        // A printed row the image edge cuts (touching the first or last two pixel rows).
        bool Cut(Row row) => row.Top <= 2 || row.Bottom >= height - 2;

        // A line other than the candidate's own, in any column, whose box centre lies on the visible part of the cut row (a read of
        // a row the edge cuts is drawn on what the image shows of it).
        bool ReadAnywhere(Candidate candidate, Row row)
        {
            for (var index = 0; index < original.Count; index++)
            {
                if (index >= candidate.Start && index < candidate.Start + candidate.Count) continue;
                if (CurrentBox(index) is not { Width: > 0, Height: > 0 } box) continue;
                var center = CenterOf(box);
                if (center >= row.Top - 1 && center <= row.Bottom + 1) return true;
            }
            return false;
        }

        // Ink cut by the image edge in the column (a printed row the image does not show whole).
        bool CutAtEdge((double Left, double Right) column, bool top)
        {
            var (left, right) = ((int)Math.Floor(column.Left), (int)Math.Ceiling(column.Right));
            var ink = top ? inkPixels(left, right, 0, 2) : inkPixels(left, right, height - 2, height);
            return ink >= Math.Max(3, 0.02 * (right - left));
        }

        string? Walk(Candidate candidate)
        {
            var multi = MultiRow(candidate);
            var pitch = PitchOf(candidate);
            var column = ColumnOf(candidate);
            var own = candidate.Lines.Select(line => line.Bbox!).ToArray();
            var (first, last) = (own.Min(CenterOf), own.Max(CenterOf));
            var (ownTop, ownBottom) = ((double)own.Min(box => box.Y) * height, (double)own.Max(box => box.Y + box.Height) * height);
            var rows = RowsOf(column);
            foreach (var upward in new[] { true, false })
            {
                var outward = upward
                    ? rows.Where(row => row.Center < first - ClaimPitch * pitch).OrderByDescending(row => row.Center)
                    : rows.Where(row => row.Center > last + ClaimPitch * pitch).OrderBy(row => row.Center);
                var edge = upward ? ownTop : ownBottom;
                var delimited = false;
                foreach (var row in outward)
                {
                    var blank = upward ? edge - row.Bottom : row.Top - edge;
                    if (blank > BlankPitch * pitch) { delimited = true; break; }
                    if (!Claimed(candidate, row.Center, column, pitch, strict: multi))
                    {
                        // A single box's run that ends on a row cut by the image edge, read by no line of any column, is
                        // delimited by the edge (the neighbouring tile or segment reads that row whole). A cut row another column
                        // reads was read: this column left it uncovered, possibly one row off (GEO-INT review M2).
                        if (!multi && Cut(row) && !ReadAnywhere(candidate, row)) { delimited = true; break; }
                        return multi ? RefinerVetoReasons.Undelimited : RefinerVetoReasons.UnreadRow;
                    }
                    if (multi) { delimited = true; break; }
                    edge = upward ? row.Top : row.Bottom;
                }
                // The run reached the image edge: a multi-row group is delimited by it unless it cuts ink close to the run; a
                // single box's run is (a row cut by the edge is shown whole by the neighbouring tile or segment).
                var toEdge = upward ? edge : height - edge;
                if (multi && !delimited && toEdge <= BlankPitch * pitch && CutAtEdge(column, upward)) return RefinerVetoReasons.Undelimited;
            }
            return null;
        }

        // Another group still Refined with a refined row on one of this group's rows, in an overlapping column.
        Candidate? Rival(Candidate candidate)
        {
            var pitch = PitchOf(candidate);
            var column = ColumnOf(candidate);
            var centers = candidate.Lines.Select(line => CenterOf(line.Bbox!)).ToArray();
            return valid.Where(other => other != candidate).FirstOrDefault(other => other.Lines.Any(line =>
                line.Bbox is { } box && Overlaps(box, column) && centers.Any(center => Math.Abs(CenterOf(box) - center) <= ClaimPitch * pitch)));
        }
    }

    /// <summary>
    /// The drift of a printed row across the image width when it exceeds a quarter of the measured row pitch (null otherwise, or
    /// when no row was measured): two columns of the image may then sit on neighbouring rows.
    /// </summary>
    public static double? TiltDrift(PrintedRowModel model, int width)
    {
        if (model.Rows.Count == 0 || model.Pitch <= 0) return null;
        var drift = Drift(model, width);
        return drift > MaxDriftPitch * model.Pitch ? drift : null;
    }

    /// <summary>
    /// The drift that decides the tilt: the larger of the page slope (median row angle) across the image width and the drift of
    /// the steep rows across their own ink width, taken at the second steepest row (GEO-INT review R-B). On curled paper or a fan
    /// of perspective the slopes of the top and the bottom cancel out in the median while each of those rows drifts; a single
    /// steep row is not enough, because the local angle of one row is pulled by any ink next to it (a stamp, a logo).
    /// </summary>
    private static double Drift(PrintedRowModel model, int width)
    {
        if (model.Rows.Count == 0) return 0;
        var page = Math.Abs(Math.Tan(model.AngleDegrees * Math.PI / 180)) * width;
        var rows = model.Rows.Select(row => Math.Abs(Math.Tan(row.AngleDegrees * Math.PI / 180)) * Math.Max(0, row.Right - row.Left))
            .OrderDescending().ToArray();
        return Math.Max(page, rows.Length >= 2 ? rows[1] : 0);
    }

    /// <summary>More than one printed row (lines with the same refined box are pieces of one row).</summary>
    private static bool MultiRow(Candidate candidate) => candidate.Lines.Select(line => line.Bbox).Distinct().Count() > 1;
}

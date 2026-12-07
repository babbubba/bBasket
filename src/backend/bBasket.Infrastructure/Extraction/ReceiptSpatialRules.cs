using bBasket.Infrastructure.Ai;

namespace bBasket.Infrastructure.Extraction;

/// <summary>
/// Versioned geometric rule (ADR-36, RECEIPT-EVIDENCE-PLAN §4-§5): whether a printed token (amount, quantity, unit price, VAT
/// rate, total, payment) can belong to the rows an accepted event or fact cites. Only boxes in segment coordinates, box quality,
/// print order and whether a printed line carries text are used: no merchant, layout or wording rule.
/// <para>
/// spatial-v2 (EVR1, reversible constants of plan §13): the vertical offset between two boxes is uncertain by the tolerance of the
/// less precise of the two (Refined 0.10, Detected 0.15 of its height: realistic detection noise of about 10 % keeps a printed row
/// demonstrably one row, and the same uncertainty is not counted twice). Estimated boxes (a share of a multi-line region) and an
/// unknown quality stay the conservative case: 0.50 of the height on each side, both added. Every relation is three-valued: true
/// when it holds for every position within tolerance, false when it fails for every position, null otherwise (including a missing
/// box). An association is Verified only when it is compatible with the rows for every position, Conflict only when it is
/// incompatible for every position, Unverified otherwise: Estimated boxes never yield a false Verified nor a false Conflict.
/// Every evidence line counts, cited or not. Security never depends on the interpreter's prompt: this check runs on every
/// association, cited explicitly or recovered.
/// </para>
/// <para>
/// spatial-v3 (GEO G1): same relations and tolerances; what changes is which boxes are Refined. ReceiptBoxRefiner now aligns the
/// transcribed rows of a region to the detected printed rows in order (rows on two lines, unread rows, rows cut by the tile) and
/// marks a box Refined only when that assignment is unique by a clear margin and on the local pitch grid, so a Refined box (the
/// 0.10 tolerance) is a measured row, never a guess.
/// </para>
/// </summary>
internal static class ReceiptSpatialRules
{
    public const string Version = "spatial-v3";

    public const decimal RefinedTolerance = 0.10m;
    public const decimal DetectedTolerance = 0.15m;
    public const decimal EstimatedTolerance = 0.50m;

    /// <summary>AmountAssociationConflict: the token is printed on the visual row of another accepted event and not on its own.</summary>
    public const string AmountOnForeignRow = "AmountOnForeignRow";
    /// <summary>AmountAssociationConflict: another accepted event's row lies between the token and every row of its own event.</summary>
    public const string AmountBeyondForeignRow = "AmountBeyondForeignRow";
    /// <summary>AmountAssociationConflict: the vertical order of two amounts is the reverse of the order of their rows.</summary>
    public const string CrossedAmountOrder = "CrossedAmountOrder";

    /// <summary>OnOwnRow: verified because the token shares a row with the claim's own text (not by stacking).</summary>
    public readonly record struct Outcome(AiAmountAssociation Association, string? Reason = null, bool OnOwnRow = false);

    /// <summary>Conservative: an Estimated (or unknown-quality) box, whose uncertainty is added to the other box's.</summary>
    private readonly record struct Band(decimal Top, decimal Bottom, decimal Slack, bool Conservative)
    {
        public decimal Height => Bottom - Top;
        public decimal Center => (Top + Bottom) / 2;
    }

    public static decimal Tolerance(string? boxQuality)
        => Enum.TryParse<AiBoxQuality>(boxQuality, false, out var quality) && Enum.IsDefined(quality)
            ? quality switch
            {
                AiBoxQuality.Refined => RefinedTolerance,
                AiBoxQuality.Detected => DetectedTolerance,
                _ => EstimatedTolerance,
            }
            : EstimatedTolerance;

    private static Band? BandOf(EvidenceLine line)
        => line.Bbox is { Height: > 0 } box
            ? new Band(box.Y, box.Y + box.Height, Tolerance(line.BoxQuality) * box.Height, Tolerance(line.BoxQuality) == EstimatedTolerance)
            : null;

    public static bool HasPosition(EvidenceLine line) => BandOf(line) is not null;

    /// <summary>
    /// Same visual row: vertical overlap of at least half the smaller height (the nominal rule, see <see cref="NominalSameRow"/>),
    /// for every position within tolerance (true), for none (false), or depending on the position (null). The pair's uncertainty
    /// is the larger of the two tolerances, or their sum when one box is Estimated. The same line is its own row.
    /// </summary>
    public static bool? SameRow(EvidenceLine a, EvidenceLine b)
    {
        if (string.Equals(a.Id, b.Id, StringComparison.Ordinal)) return true;
        if (BandOf(a) is not { } x || BandOf(b) is not { } y) return null;
        var overlap = Math.Min(x.Bottom, y.Bottom) - Math.Max(x.Top, y.Top);
        var half = Math.Min(x.Height, y.Height) / 2;
        var slack = x.Conservative || y.Conservative ? x.Slack + y.Slack : Math.Max(x.Slack, y.Slack);
        if (overlap - slack >= half) return true;
        if (overlap + slack < half) return false;
        return null;
    }

    /// <summary>a is on a visual row strictly above b's.</summary>
    public static bool? Above(EvidenceLine a, EvidenceLine b) => SameRow(a, b) switch
    {
        false => BandOf(a)!.Value.Center < BandOf(b)!.Value.Center,
        true => false,
        null => null,
    };

    /// <summary>x is on a visual row strictly between the rows of a and b.</summary>
    public static bool? Between(EvidenceLine x, EvidenceLine a, EvidenceLine b)
        => Or(And(Above(a, x), Above(x, b)), And(Above(b, x), Above(x, a)));

    /// <summary>
    /// The association of a token printed in <paramref name="token"/> with an event or fact. <paramref name="own"/> are the other
    /// lines the claim cites (never the token's line); <paramref name="others"/> the lines cited by the other accepted claims
    /// (the token's line included when another claim cites it too); <paramref name="strangers"/> every other printed line with
    /// content that no accepted claim cites (uncited descriptions, header or footer text, rows read as notes or information).
    /// <paramref name="amountOnly"/>: the token's line prints nothing but amounts and currency signs (no text of its own).
    /// <list type="bullet">
    /// <item>SameRow: the token shares a visual row with the claim's anchor (its first positioned own line, in the order given):
    /// Verified, on its own row. Sharing a row with another own line only is not enough (stacked rules apply).</item>
    /// <item>Foreign: the token is on another claim's row and on none of its own: Conflict. Beyond: another claim's row lies
    /// between the token and every own row: Conflict.</item>
    /// <item>Stacked (an article printed on two rows, the amount on the last): Verified only when an own line is surely above the
    /// token (reading order) with no other printed line, cited or not, surely off the rows in between, and no other printed line
    /// can share the token's row. Anything uncertain is Unverified.</item>
    /// <item>A claim citing only the token's line: a Conflict when another claim's line is surely on its row; Unverified when an
    /// uncited text is surely on it; otherwise on its own row when that line carries its own text (Verified with a position,
    /// Unverified without boxes: RECEIPT-EVIDENCE-PLAN §5). An amount-only line is never Verified (nothing ties the amount to
    /// the claim), and a Conflict when an uncited text is surely on its row too, unless <paramref name="document"/> (a total or a
    /// payment, whose label may be that text): then Unverified, never dropped.</item>
    /// </list>
    /// An amount on its own row is never demoted by a crossing.
    /// </summary>
    public static Outcome Assess(EvidenceLine token, IReadOnlyCollection<EvidenceLine> own, IReadOnlyCollection<EvidenceLine> others,
        IReadOnlyCollection<EvidenceLine>? strangers = null, bool amountOnly = false, bool document = false)
    {
        strangers ??= [];
        var foreignLines = others.Where(line => !string.Equals(line.Id, token.Id, StringComparison.Ordinal)).ToArray();
        var tokenCitedElsewhere = foreignLines.Length < others.Count;
        if (own.Count == 0)
        {
            if (!HasPosition(token)) return new(AiAmountAssociation.Unverified, OnOwnRow: !amountOnly);
            // Row occupancy holds whatever the token's line prints (round 2, mn2: a VAT class letter beside the amount is no
            // description): another claim's line surely on the row is a Conflict, an uncited text surely on it leaves the amount
            // Unverified and off its own row (the uncited row is then reported).
            var claimed = Any(foreignLines.Select(line => SameRow(line, token)));
            var occupied = Any(strangers.Select(line => SameRow(line, token)));
            // A document fact or payment (round 3) is never dropped for an uncited text on its row: that text may be its own
            // label printed in a separate box. Kept Unverified (the row is reported); another claim's row is still a Conflict.
            if (claimed == true || (amountOnly && (tokenCitedElsewhere || (occupied == true && !document))))
                return new(AiAmountAssociation.Conflict, AmountOnForeignRow);
            if (amountOnly || occupied == true) return new(AiAmountAssociation.Unverified);
            return new(tokenCitedElsewhere ? AiAmountAssociation.Unverified : AiAmountAssociation.Verified, OnOwnRow: true);
        }
        if (!HasPosition(token) || !own.Any(HasPosition)) return new(AiAmountAssociation.Unverified);
        // On its own row only when the claim's anchor (its first positioned own line in print order, the description) shares the
        // token's row (round 2, MJ1): an own secondary box (a promotion label, a VAT box) printed on another article's row does
        // not make that row the claim's. Otherwise the stacked rules below apply.
        var anchor = own.First(HasPosition);
        if (SameRow(anchor, token) == true) return new(AiAmountAssociation.Verified, OnOwnRow: true);
        var ownRow = Any(own.Select(line => SameRow(line, token)));
        var foreignRow = Any(others.Select(line => SameRow(line, token)));
        var beyond = Any(foreignLines.Select(line => All(own.Select(mine => Between(line, mine, token)))));
        if (ownRow == false && foreignRow == true) return new(AiAmountAssociation.Conflict, AmountOnForeignRow);
        if (ownRow == false && beyond == true) return new(AiAmountAssociation.Conflict, AmountBeyondForeignRow);
        if (foreignRow != false || beyond != false) return new(AiAmountAssociation.Unverified);
        // Stacked: every other printed line (cited or not) surely off the token's row, and an own line surely above the token with
        // every other printed line surely outside the rows between them.
        var foreignOrStranger = foreignLines.Concat(strangers).ToArray();
        if (Any(strangers.Select(line => SameRow(line, token))) != false) return new(AiAmountAssociation.Unverified);
        var stacked = own.Any(mine => Above(mine, token) == true &&
            foreignOrStranger.All(line => Between(line, mine, token) == false));
        return stacked ? new(AiAmountAssociation.Verified) : new(AiAmountAssociation.Unverified);
    }

    /// <summary>
    /// Two claims whose rows are in one vertical order and whose tokens are in the opposite one, for every position within
    /// tolerance (an amount rotated onto a neighbour's article).
    /// </summary>
    public static bool Crossed(EvidenceLine anchorA, EvidenceLine tokenA, EvidenceLine anchorB, EvidenceLine tokenB)
        => (Above(anchorA, anchorB) == true && Above(tokenB, tokenA) == true) ||
           (Above(anchorB, anchorA) == true && Above(tokenA, tokenB) == true);

    /// <summary>
    /// Candidates on the visual row of the cited lines: Verified when on the row of a cited line for every position, Possible when
    /// that depends on the position (both boxes known). Candidates without a box, or cited lines without one, are in neither.
    /// </summary>
    public static (IReadOnlyList<EvidenceLine> Verified, IReadOnlyList<EvidenceLine> Possible) RowNeighbours(
        IReadOnlyCollection<EvidenceLine> cited, IEnumerable<EvidenceLine> candidates)
    {
        var verified = new List<EvidenceLine>();
        var possible = new List<EvidenceLine>();
        var placed = cited.Where(HasPosition).ToArray();
        if (placed.Length == 0) return (verified, possible);
        foreach (var candidate in candidates.Where(HasPosition))
        {
            var row = Any(placed.Select(line => SameRow(line, candidate)));
            if (row == true) verified.Add(candidate);
            else if (row is null) possible.Add(candidate);
        }
        return (verified, possible);
    }

    /// <summary>
    /// Visual rows of the segment for the interpreter prompt (receipt-interpret-v6): lines with a box are grouped in order of
    /// vertical centre by nominal overlap (at least half the smaller height) with a line of the current row; rows are numbered
    /// R1.. from the top. A line gets null when its position is unknown or its row is ambiguous within tolerance (a member is not
    /// surely on the row, or surely off another row). Deterministic: ties are broken by print order.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> VisualRows(IEnumerable<EvidenceLine> lines)
    {
        var all = lines.ToArray();
        var result = all.ToDictionary(line => line.Id, _ => (string?)null, StringComparer.Ordinal);
        var placed = all.Where(HasPosition).OrderBy(line => BandOf(line)!.Value.Center).ThenBy(line => line.Order).ToArray();
        var rows = new List<List<EvidenceLine>>();
        foreach (var line in placed)
        {
            if (rows.Count > 0 && rows[^1].Any(member => Nominal(member, line))) rows[^1].Add(line);
            else rows.Add([line]);
        }
        var ambiguous = new bool[rows.Count];
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            if (row.Any(a => row.Any(b => SameRow(a, b) != true))) ambiguous[index] = true;
            for (var other = index + 1; other < rows.Count; other++)
            {
                if (!row.Any(a => rows[other].Any(b => SameRow(a, b) != false))) continue;
                ambiguous[index] = true;
                ambiguous[other] = true;
            }
        }
        for (var index = 0; index < rows.Count; index++)
        {
            if (ambiguous[index]) continue;
            foreach (var line in rows[index]) result[line.Id] = $"R{index + 1}";
        }
        return result;
    }

    private static bool Nominal(EvidenceLine a, EvidenceLine b)
    {
        var x = BandOf(a)!.Value;
        var y = BandOf(b)!.Value;
        return Math.Min(x.Bottom, y.Bottom) - Math.Max(x.Top, y.Top) >= Math.Min(x.Height, y.Height) / 2;
    }

    public static bool NominalSameRow(EvidenceLine a, EvidenceLine b) => HasPosition(a) && HasPosition(b) && Nominal(a, b);

    private static bool? And(bool? a, bool? b) => a == false || b == false ? false : a == true && b == true ? true : null;

    private static bool? Or(bool? a, bool? b) => a == true || b == true ? true : a == false && b == false ? false : null;

    private static bool? Any(IEnumerable<bool?> values) => values.Aggregate((bool?)false, Or);

    private static bool? All(IEnumerable<bool?> values) => values.Aggregate((bool?)true, And);
}

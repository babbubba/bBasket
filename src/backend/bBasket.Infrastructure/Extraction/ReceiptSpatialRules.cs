using bBasket.Infrastructure.Ai;

namespace bBasket.Infrastructure.Extraction;

/// <summary>
/// Versioned geometric rule spatial-v1 (ADR-36, RECEIPT-EVIDENCE-PLAN §4-§5): whether a printed token (amount, quantity, unit
/// price, VAT rate, total, payment) can belong to the rows an accepted event or fact cites. Only boxes in segment coordinates,
/// box quality and print order are used: no merchant, layout or wording rule.
/// <para>
/// Each box may lie anywhere within a vertical tolerance of its nominal position, proportional to its height and to how it was
/// obtained (Refined 0.10, Detected 0.25, Estimated 0.50 of the box height; an unknown quality counts as Estimated). Every
/// relation is three-valued: true when it holds for every position within tolerance, false when it fails for every position,
/// null otherwise (including a missing box). An association is Verified only when it is compatible with the rows for every
/// position, Conflict only when it is incompatible for every position, Unverified otherwise: Estimated boxes never yield a false
/// Verified nor a false Conflict. Security never depends on the interpreter's prompt: this check runs on every association,
/// cited explicitly or recovered.
/// </para>
/// </summary>
internal static class ReceiptSpatialRules
{
    public const string Version = "spatial-v1";

    public const decimal RefinedTolerance = 0.10m;
    public const decimal DetectedTolerance = 0.25m;
    public const decimal EstimatedTolerance = 0.50m;

    /// <summary>AmountAssociationConflict: the token is printed on the visual row of another accepted event and not on its own.</summary>
    public const string AmountOnForeignRow = "AmountOnForeignRow";
    /// <summary>AmountAssociationConflict: another accepted event's row lies between the token and every row of its own event.</summary>
    public const string AmountBeyondForeignRow = "AmountBeyondForeignRow";
    /// <summary>AmountAssociationConflict: the vertical order of two amounts is the reverse of the order of their rows.</summary>
    public const string CrossedAmountOrder = "CrossedAmountOrder";

    /// <summary>OnOwnRow: verified because the token shares a row with the claim's own text (not by stacking).</summary>
    public readonly record struct Outcome(AiAmountAssociation Association, string? Reason = null, bool OnOwnRow = false);

    private readonly record struct Band(decimal Top, decimal Bottom, decimal Slack)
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
        => line.Bbox is { Height: > 0 } box ? new Band(box.Y, box.Y + box.Height, Tolerance(line.BoxQuality) * box.Height) : null;

    public static bool HasPosition(EvidenceLine line) => BandOf(line) is not null;

    /// <summary>
    /// Same visual row: vertical overlap of at least half the smaller height (the nominal rule of the assembler), for every
    /// position within tolerance (true), for none (false), or depending on the position (null). The same line is its own row.
    /// </summary>
    public static bool? SameRow(EvidenceLine a, EvidenceLine b)
    {
        if (string.Equals(a.Id, b.Id, StringComparison.Ordinal)) return true;
        if (BandOf(a) is not { } x || BandOf(b) is not { } y) return null;
        var overlap = Math.Min(x.Bottom, y.Bottom) - Math.Max(x.Top, y.Top);
        var half = Math.Min(x.Height, y.Height) / 2;
        var slack = x.Slack + y.Slack;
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
    /// (the token's line included when another claim cites it too). SameRow: the token shares a visual row with an own line.
    /// Stacked: no own row, but no foreign row on the token's row and none between it and the own rows (an article printed on two
    /// rows, the amount on the last). Foreign: the token is on another claim's row and on none of its own. Beyond: another claim's
    /// row lies between the token and every own row. A claim citing only the token's line is on its own row: Verified when that
    /// line has a position, Unverified without boxes (RECEIPT-EVIDENCE-PLAN §5: no box, no verification; the pairing is then only
    /// the transcriber's reading). It is never demoted by a crossing either way.
    /// </summary>
    public static Outcome Assess(EvidenceLine token, IReadOnlyCollection<EvidenceLine> own, IReadOnlyCollection<EvidenceLine> others)
    {
        if (own.Count == 0) return new(HasPosition(token) ? AiAmountAssociation.Verified : AiAmountAssociation.Unverified, OnOwnRow: true);
        if (!HasPosition(token) || !own.Any(HasPosition)) return new(AiAmountAssociation.Unverified);
        var ownRow = Any(own.Select(line => SameRow(line, token)));
        if (ownRow == true) return new(AiAmountAssociation.Verified, OnOwnRow: true);
        var foreignRow = Any(others.Select(line => SameRow(line, token)));
        var beyond = Any(others.Where(line => !string.Equals(line.Id, token.Id, StringComparison.Ordinal))
            .Select(line => All(own.Select(mine => Between(line, mine, token)))));
        if (ownRow == false && foreignRow == true) return new(AiAmountAssociation.Conflict, AmountOnForeignRow);
        if (ownRow == false && beyond == true) return new(AiAmountAssociation.Conflict, AmountBeyondForeignRow);
        return foreignRow == false && beyond == false ? new(AiAmountAssociation.Verified) : new(AiAmountAssociation.Unverified);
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

    private static bool? And(bool? a, bool? b) => a == false || b == false ? false : a == true && b == true ? true : null;

    private static bool? Or(bool? a, bool? b) => a == true || b == true ? true : a == false && b == false ? false : null;

    private static bool? Any(IEnumerable<bool?> values) => values.Aggregate((bool?)false, Or);

    private static bool? All(IEnumerable<bool?> values) => values.Aggregate((bool?)true, And);
}

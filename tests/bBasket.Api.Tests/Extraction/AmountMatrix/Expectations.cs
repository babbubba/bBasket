namespace bBasket.Api.Tests.Extraction.AmountMatrix;

/// <summary>
/// TARGET behaviour of one experiment after the whole EV epic (ADR-36): every printed amount is assembled on its own printed row, or
/// explicitly flagged (anomaly, Unverified, Conflict); never silently lost, mis-associated or double counted. Items / Footer are the
/// outcomes allowed for the purchase and discount rows / for the total and the payment.
/// EV06c (final matrix, after WP-A, C, B, D): every expectation is active. The pending markers of EV06b were all closed by
/// EV01/EV02/EV03 and the review rounds (the last ones by EV02, including H5D/both of the EV03 addendum: the tile merge keeps one
/// read of the disagreeing row and the assembler drops a field printed on another row with SpatialConflict), so a regression fails
/// the active theory instead of hiding in a skipped one.
/// </summary>
internal sealed record Expectation(string Scenario, string Mode, RowOutcome[] Items, RowOutcome[] Footer, string Why)
{
    public string Id => $"{Scenario}/{Mode}";
}

internal static class Expectations
{
    private static readonly RowOutcome[] Exact = [RowOutcome.Assembled];
    private static readonly RowOutcome[] OrFlagged = [RowOutcome.Assembled, RowOutcome.Flagged];
    private static readonly RowOutcome[] OrFlaggedOrForeign = [RowOutcome.Assembled, RowOutcome.Flagged, RowOutcome.ForeignUnverified];
    private static readonly RowOutcome[] NeverClean = [RowOutcome.Flagged, RowOutcome.ForeignUnverified];

    private static Expectation E(string scenario, string mode, RowOutcome[]? items = null, RowOutcome[]? footer = null,
        string why = "every amount on its own row") => new(scenario, mode, items ?? Exact, footer ?? Exact, why);

    public static readonly IReadOnlyList<Expectation> All = Build();

    public static Expectation Get(string scenario, string mode) => All.Single(item => item.Scenario == scenario && item.Mode == mode);

    private static List<Expectation> Build()
    {
        var overrides = new List<Expectation>
        {
            // D1/D2: TableRow text = description only; price and VAT live in cells. Target: canonical text from cells, no loss.
            E("H1", "both", why: "price in cells only must still be a token"),
            E("H1", "desc", why: "price in cells only must still be a token"),
            E("H1T", "both", why: "as H1 on two tiles"),
            E("H1T", "desc", why: "as H1 on two tiles"),
            // Without boxes the price of a description-only citation cannot be reached: an explicit anomaly is the target.
            E("H2N", "desc", OrFlagged, OrFlagged, why: "no boxes: an unreachable price must be named"),
            E("H3N", "desc", OrFlagged, OrFlagged, why: "no boxes: an unreachable price must be named"),
            // D3: total label and value in separate boxes, label cited alone: recovered on the verified visual row / adjacent row.
            E("H4", "desc", why: "total value in the box next to its label"),
            E("H4C", "desc", why: "total label and value on one visual row"),
            E("H4CN", "desc", footer: OrFlagged, why: "no boxes, column-wise footer: total may only be flagged"),
            // D6: tiles disagree on the overlap row. One read survives once, the disagreement is named; never lost, never twice.
            E("H5D", "both", OrFlagged, why: "overlap row read by both tiles"),
            E("H5D", "desc", OrFlagged, why: "overlap row read by both tiles"),
            E("H5D0", "both", OrFlagged, why: "disagreeing overlap row, refiner cannot snap"),
            E("H5D0", "desc", OrFlagged, why: "disagreeing overlap row, refiner cannot snap"),
            // Price boxes shifted by 0.60 of the row height: ambiguous, so flagged is as good as assembled.
            E("H5S", "desc", OrFlaggedOrForeign, why: "shifted price boxes are ambiguous"),
            // D4: prices paired with the wrong row. Never accepted unmarked: amount dropped and named, or accepted but Unverified.
            E("ROT", "both", NeverClean, why: "every price printed one row lower than its description"),
            E("ROT", "desc", NeverClean, why: "every price printed one row lower than its description"),
            // D5: a discount row read as a Note must not be attached silently (needs the price token from WP-A, the check from WP-B).
            E("DNOTE", "both", OrFlagged, why: "discount cited as Note"),
            E("DNOTE", "desc", OrFlagged, why: "discount cited as Note"),
            // D3: amount null on a verified visual row holding one unused money token: recovered.
            E("NULLAMT", "both", why: "amount null, price on the verified visual row"),
            E("NULLAMT", "desc", why: "amount null, price on the verified visual row"),
            // EVR1: interpreter mistakes. The row it gets wrong is named (anomaly) or kept out of the market (Unverified/Conflict).
            E("SKIP", "both", OrFlagged, why: "skipped row: its amount must be named"),
            E("SKIP", "desc", OrFlagged, why: "skipped row: its amount must be named"),
            E("HDR", "both", OrFlaggedOrForeign, why: "header cited as an Item"),
            E("HDR", "desc", OrFlaggedOrForeign, why: "header cited as an Item"),
            E("INFO", "both", OrFlagged, why: "item row absorbed by an Info event"),
            E("INFO", "desc", OrFlagged, why: "item row absorbed by an Info event"),
            E("DUP", "both", OrFlagged, why: "one row cited by two items"),
            E("DUP", "desc", OrFlagged, why: "one row cited by two items"),
            E("DUPS", "both", OrFlagged, why: "one row cited by two items"),
            E("DUPS", "desc", OrFlagged, why: "one row cited by two items"),
            E("NEIGH", "both", OrFlaggedOrForeign, why: "amount taken from the next row"),
            E("NEIGH", "desc", OrFlaggedOrForeign, why: "amount taken from the next row"),
            E("NEIGHS", "both", OrFlaggedOrForeign, why: "amount taken from the next row"),
            E("NEIGHS", "desc", OrFlaggedOrForeign, why: "amount taken from the next row"),
        };
        return [.. TranscriberAnswers.All.SelectMany(scenario => OracleModes.All.Select(mode =>
            overrides.SingleOrDefault(item => item.Scenario == scenario.Name && item.Mode == mode) ?? E(scenario.Name, mode)))];
    }

    /// <summary>Scenarios whose layout carries no box at all: nothing can be verified, so Unverified is the best association.</summary>
    public static bool HasNoBoxes(string scenario) => scenario is "H2N" or "H3N" or "H4CN";

    /// <summary>
    /// Target association status of an assembled purchase line (spatial rule, WP-B): Verified when boxes confirm the row, Unverified
    /// without boxes. NotAssessed is the legacy value and is never acceptable for a freshly assembled line.
    /// </summary>
    public static string[] AllowedAssociations(string scenario)
        => HasNoBoxes(scenario) ? ["Unverified"] : ["Verified", "Unverified"];
}

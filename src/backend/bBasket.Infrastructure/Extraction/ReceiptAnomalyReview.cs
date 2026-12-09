using bBasket.Domain.Pricing;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Persistence;

namespace bBasket.Infrastructure.Extraction;

/// <summary>
/// Review status of the anomalies a stored extraction reported (X3). Nothing is stored: the status is computed at every read from
/// the draft's current lines, so it persists after a refresh and the original evidence is never touched. An anomaly is never
/// resolved because the totals add up: only the line it belongs to can resolve it (an amount saved on the unread line). New
/// extractions carry the line identity; older ones are matched by (page, segment, printed text) in print order, and a match
/// that is not unambiguous stays <c>NeedsVerification</c>.
/// </summary>
public static class ReceiptAnomalyReview
{
    private const string AmountMissingWarning = "LineAmountMissing";

    public static ReceiptReviewDetails Apply(ReceiptReviewDetails details, IReadOnlyList<ReceiptLineVersion> lines,
        IReadOnlyDictionary<Guid, (int? Page, int? Segment)> lineSegments)
    {
        var anomalies = details.Anomalies;
        // The segment-level "amount association unverified" warning stays active only while a line still needs the owner's word.
        var warnings = lines.Any(line => AssociationOf(line) is LineAmountAssociation.Unverified or LineAmountAssociation.Conflict)
            ? details.Warnings : details.Warnings.Where(code => code != ReceiptExtractionWarnings.AmountAssociationUnverified).ToArray();
        if (anomalies is null || anomalies.Count == 0) return details with { ActiveWarnings = warnings };

        var byIdentity = lines.ToDictionary(row => row.LineIdentityId);
        var ordered = lines.OrderBy(row => row.Sequence).ToArray();
        var status = new string[anomalies.Count];
        var legacy = new Dictionary<(int Page, int Segment, string Text), List<int>>();
        for (var index = 0; index < anomalies.Count; index++)
        {
            var anomaly = anomalies[index];
            status[index] = ReceiptAnomalyStatus.Open;
            if (anomaly.Code == ReceiptAnomalyCodes.AmountAssociationConflict)
            {
                // ADR-36: resolved only by the owner on the line itself (the amount edited, or the line attested); never by totals.
                // Without a line link nothing can resolve it: it stays Open.
                if (anomaly.LineIdentityId is { } linked)
                    status[index] = byIdentity.TryGetValue(linked, out var associated) ? OfAssociation(associated) : ReceiptAnomalyStatus.NeedsVerification;
                continue;
            }
            if (anomaly.Code != ReceiptAnomalyCodes.UnreadAmount) continue;
            if (anomaly.LineIdentityId is { } identity)
                status[index] = byIdentity.TryGetValue(identity, out var line) ? OfLine(line) : ReceiptAnomalyStatus.NeedsVerification;
            else if (anomaly.RawText is { Length: > 0 } text)
            {
                if (!legacy.TryGetValue((anomaly.PageIndex, anomaly.SegmentIndex, text), out var group))
                    legacy[(anomaly.PageIndex, anomaly.SegmentIndex, text)] = group = [];
                group.Add(index);
            }
            else status[index] = ReceiptAnomalyStatus.NeedsVerification;
        }

        foreach (var ((page, segment, text), group) in legacy)
        {
            // Same printed text on the same segment: the k-th anomaly is the k-th such line. A different count means a line was
            // added, removed or merged since the extraction: nobody can tell which, so each one is for the owner to verify.
            var candidates = ordered.Where(row => row.RawText == text && (!lineSegments.TryGetValue(row.LineIdentityId, out var place) ||
                (place.Page is null || place.Page == page) && (place.Segment is null || place.Segment == segment))).ToArray();
            for (var k = 0; k < group.Count; k++)
                status[group[k]] = candidates.Length == group.Count ? OfLine(candidates[k]) : ReceiptAnomalyStatus.NeedsVerification;
        }

        var reviewed = anomalies.Select((anomaly, index) => anomaly with { Status = status[index] }).ToArray();
        var unread = reviewed.Where(row => row.Code == ReceiptAnomalyCodes.UnreadAmount).ToArray();
        var active = unread.Length > 0 && unread.All(row => row.Status is ReceiptAnomalyStatus.ResolvedManual or ReceiptAnomalyStatus.ResolvedAuto)
            ? warnings.Where(code => code != AmountMissingWarning).ToArray() : warnings;
        return details with { Anomalies = reviewed, ActiveWarnings = active };
    }

    private static string OfAssociation(ReceiptLineVersion line)
        => AssociationOf(line) is LineAmountAssociation.Manual or LineAmountAssociation.Attested
            ? ReceiptAnomalyStatus.ResolvedManual : ReceiptAnomalyStatus.Open;

    /// <summary>The association the line really has: a Manual line showing its extracted amount reads as Unverified.</summary>
    private static LineAmountAssociation AssociationOf(ReceiptLineVersion line)
        => LineAmountAssociations.Effective(line.AmountAssociation, line.ManualLineAmount, line.PrintedAmount);

    private static string OfLine(ReceiptLineVersion line)
        => line.ManualLineAmount.HasValue || line.PrintedAmount.HasValue ? ReceiptAnomalyStatus.ResolvedManual : ReceiptAnomalyStatus.Open;
}

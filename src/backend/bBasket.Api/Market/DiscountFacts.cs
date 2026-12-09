using bBasket.Domain.Pricing;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Market;

/// <summary>
/// The one builder of the discount facts of a receipt line, shared by the price projection (market eligibility) and the personal
/// price list (promotion shown to the owner), so both always read a promotion the same way:
/// <list type="bullet">
/// <item>a line discount is a published Discount component on the line, or one included in a Counted Base component of the line;</item>
/// <item>an unattributed document discount is a Discount without line that is not Personal and not included in another component.</item>
/// </list>
/// The classification itself is <see cref="PricePublicationPolicy.PromotionOf"/>.
/// </summary>
internal static class DiscountFacts
{
    internal sealed record LineFacts(LineDiscountFact[] LineDiscounts, bool UnattributedDocumentDiscount)
    {
        public PromotionKind Promotion => PricePublicationPolicy.PromotionOf(LineDiscounts, UnattributedDocumentDiscount);
    }

    /// <summary>
    /// The published Base and Discount components of the given revisions, by revision. The source decides the scope: the caller's
    /// workspace filter, or every workspace for the projection. The receipt ids keep the lookup on the snapshot index.
    /// </summary>
    public static async Task<ILookup<Guid, ReceiptEconomicComponent>> LoadAsync(IQueryable<ReceiptEconomicComponent> components,
        Guid[] receiptIds, Guid[] revisionIds, CancellationToken ct)
    {
        if (revisionIds.Length == 0) return Array.Empty<ReceiptEconomicComponent>().ToLookup(row => row.SnapshotId);
        var rows = await components.AsNoTracking().Where(row => receiptIds.Contains(row.ReceiptId) && revisionIds.Contains(row.SnapshotId) &&
            row.IsPublished && (row.Kind == EconomicComponentKind.Base || row.Kind == EconomicComponentKind.Discount)).ToListAsync(ct);
        return rows.ToLookup(row => row.SnapshotId);
    }

    /// <summary>The Base and Discount components of one working draft (the attestation endpoint and the draft view).</summary>
    public static async Task<ReceiptEconomicComponent[]> DraftComponentsAsync(IQueryable<ReceiptEconomicComponent> components,
        Guid receiptId, Guid draftId, CancellationToken ct)
        => await components.AsNoTracking().Where(row => row.ReceiptId == receiptId && row.SnapshotId == draftId && !row.IsPublished &&
            (row.Kind == EconomicComponentKind.Base || row.Kind == EconomicComponentKind.Discount)).ToArrayAsync(ct);

    /// <summary>
    /// The line versions whose net depends on at least one line discount (<see cref="For"/>, so the same reading as the projection):
    /// used to hold their shared price while extracted amounts are not trusted.
    /// </summary>
    public static HashSet<Guid> DiscountedLines(IEnumerable<ReceiptEconomicComponent> snapshotComponents)
    {
        var components = snapshotComponents.Where(row => row.Kind is EconomicComponentKind.Base or EconomicComponentKind.Discount).ToArray();
        return components.Where(row => row.LineVersionId.HasValue).Select(row => row.LineVersionId!.Value).Distinct()
            .Where(line => For(components, line).LineDiscounts.Length > 0).ToHashSet();
    }

    /// <summary>The discount facts of one line from the published Base and Discount components of its revision.</summary>
    public static LineFacts For(IEnumerable<ReceiptEconomicComponent> revisionComponents, Guid lineVersionId)
    {
        var components = revisionComponents as IReadOnlyCollection<ReceiptEconomicComponent> ?? revisionComponents.ToArray();
        var bases = components.Where(row => row.Kind == EconomicComponentKind.Base && row.Inclusion == EconomicInclusion.Counted)
            .ToDictionary(row => row.Id);
        var discounts = components.Where(row => row.Kind == EconomicComponentKind.Discount).ToArray();
        var line = discounts.Where(row => row.Inclusion == EconomicInclusion.IncludedInOther
                ? row.ParentComponentId is { } parent && bases.GetValueOrDefault(parent)?.LineVersionId == lineVersionId
                : row.LineVersionId == lineVersionId)
            .Select(row => new LineDiscountFact(row.SignedAmount, row.Attribution switch
            {
                DiscountAttribution.General => DiscountOrigin.General, DiscountAttribution.Personal => DiscountOrigin.Personal,
                _ => DiscountOrigin.Unknown
            }, row.Inclusion != EconomicInclusion.Unknown)).ToArray();
        var unattributed = discounts.Any(row => row.LineVersionId == null && row.Attribution != DiscountAttribution.Personal &&
            row.Inclusion != EconomicInclusion.IncludedInOther);
        return new LineFacts(line, unattributed);
    }
}

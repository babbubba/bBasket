using bBasket.Api.Catalog;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Market;

/// <summary>
/// Machine-readable corrective action per price-source reason (the codes of <c>PricePublicationPolicy</c>, which this does not
/// change). The UI maps each code to a label and a target; the server never performs the action. A reason may have several
/// actions (for example VerifiedIdentityRequired when both the product and the store are missing); the first is the primary one.
/// </summary>
internal static class PriceSourceAdvice
{
    public const string ProposeOrLinkProduct = "ProposeOrLinkProduct";
    public const string AssociateStore = "AssociateStore";
    public const string CorrectQuantity = "CorrectQuantity";
    public const string CorrectPrice = "CorrectPrice";
    public const string EnableSharing = "EnableSharing";
    public const string ReviewReceipt = "ReviewReceipt";
    public const string WaitForCuratorReview = "WaitForCuratorReview";
    public const string Reevaluate = "Reevaluate";
    public const string None = "None";

    public static string[] For(string? reason, bool missingProduct, bool missingStore) => reason switch
    {
        "VerifiedIdentityRequired" => (missingProduct, missingStore) switch
        {
            (true, true) => [ProposeOrLinkProduct, AssociateStore],
            (true, false) => [ProposeOrLinkProduct],
            (false, true) => [AssociateStore],
            _ => [Reevaluate]
        },
        "IdentitySuspended" or "FormatUnitUnknown" => [WaitForCuratorReview],
        "QuantityUncertain" or "SaleUnitUnknown" => [CorrectQuantity],
        "PriceUnknown" => [CorrectPrice],
        "PriceOptInRequired" => [EnableSharing],
        "ReceiptDiscrepancy" or "CurrencyUnknown" or "AttributionUnknown" or "NormalizationUnknown" or "PriceOutsidePrecision" => [ReviewReceipt],
        "Evaluating" => [Reevaluate],
        _ => [None]
    };
}

/// <summary>
/// Owner diagnostics of the workspace's price sources: filtered list with printed description and corrective action, summary by
/// status and reason, and the owner-triggered re-evaluation (same projection, same locks as a publication; it never grants consent).
/// </summary>
internal sealed class PriceSourceDiagnostics(BasketDbContext db, PrivateWriter writer, PriceProjection prices)
{
    private const int DefaultLimit = 50;
    private const int MaxReceipts = 100;

    public async Task<PriceSourcesView> ListAsync(string? status, string? reason, Guid? receiptId, Guid? lineIdentityId, bool? current,
        int? limit, string? cursor, CancellationToken ct)
    {
        var take = limit ?? DefaultLimit;
        if (take is < 1 or > 200) throw new CatalogApiException(422, "invalid_limit");
        PriceSourceStatus? wanted = null;
        if (status is not null)
            wanted = Enum.TryParse<PriceSourceStatus>(status, false, out var parsed) && Enum.IsDefined(parsed) ? parsed : throw new CatalogApiException(422, "invalid_status");
        if (reason is not null && (reason.Length is 0 or > 64 || !reason.All(char.IsAsciiLetterOrDigit))) throw new CatalogApiException(422, "invalid_reason");
        if (receiptId == Guid.Empty || lineIdentityId == Guid.Empty) throw new CatalogApiException(422, "invalid_filter");
        Guid? after = null;
        if (cursor is not null) after = Guid.TryParse(cursor, out var id) ? id : throw new CatalogApiException(422, "invalid_cursor");

        // The persistence filter scopes every table here to the caller's workspace: a workspace never sees another one's sources.
        var query = Scope(receiptId, lineIdentityId);
        if (wanted is { } statusValue) query = query.Where(row => row.Source.Status == statusValue);
        if (reason is not null) query = query.Where(row => row.Source.Reason == reason);
        if (current == true) query = query.Where(row => row.Source.Status != PriceSourceStatus.Withdrawn);
        if (after is { } afterId) query = query.Where(row => row.Source.Id.CompareTo(afterId) > 0);
        var rows = await query.OrderBy(row => row.Source.Id).Take(take + 1).Select(row => new
        {
            row.Source.Id, row.Source.ReceiptId, row.Source.RevisionId, row.Source.LineIdentityId, row.Source.Status, row.Source.Reason,
            row.Source.RuleVersion, row.Source.UpdatedAt, row.ReceiptDate, row.Printed, row.LineKind, row.ProductId, row.ProductName,
            row.StoreId, row.MissingProduct, row.MissingStore,
            AuthorizationVersion = db.ContributionAuthorizations.Where(auth => auth.Id == row.Source.AuthorizationId).Select(auth => (long?)auth.Version).FirstOrDefault()
        }).ToListAsync(ct);
        var page = rows.Take(take).Select(row =>
        {
            var actions = PriceSourceAdvice.For(row.Reason, row.MissingProduct, row.MissingStore);
            return new PriceSourceView(row.Id, row.ReceiptId, row.RevisionId, row.LineIdentityId, row.Status.ToString(), row.Reason, row.RuleVersion,
                row.AuthorizationVersion, row.Status == PriceSourceStatus.Published, row.UpdatedAt, row.ReceiptDate, row.Printed,
                row.LineKind?.ToString(), row.ProductId, row.ProductName, row.StoreId, row.MissingProduct, row.MissingStore, actions[0], actions);
        }).ToArray();
        return new PriceSourcesView(page, rows.Count > take ? page[^1].Id.ToString() : null, await SummaryAsync(receiptId, lineIdentityId, ct));
    }

    public async Task<PriceSourcesReevaluateView> ReevaluateAsync(PriceSourcesReevaluateInput? input, CancellationToken ct)
    {
        var receiptIds = input?.ReceiptIds?.Distinct().ToArray();
        if (receiptIds is not null && (receiptIds.Length is 0 or > MaxReceipts || receiptIds.Any(id => id == Guid.Empty)))
            throw new CatalogApiException(422, "invalid_receipt_selection");
        return await writer.RunAsync(async () =>
        {
            var workspace = writer.Workspace;
            // Same lock order as a receipt publication: shared catalog gate, shared workspace price lock, then rows by id.
            await prices.LockReceiptPublicationAsync(workspace, ct);
            if (receiptIds is not null &&
                await db.Receipts.AsNoTracking().CountAsync(row => receiptIds.Contains(row.Id), ct) != receiptIds.Length)
                throw new CatalogApiException(404, "not_found");
            var evaluated = await db.PriceObservationSources.AsNoTracking().CountAsync(row => row.Status != PriceSourceStatus.Withdrawn &&
                (receiptIds == null || receiptIds.Contains(row.ReceiptId)), ct);
            var changed = receiptIds is null
                ? await prices.ReevaluateWorkspaceAsync(workspace, ct)
                : await prices.ReevaluateReceiptsAsync(workspace, receiptIds, ct);
            return new PriceSourcesReevaluateView(evaluated, changed, await SummaryAsync(null, null, ct));
        }, ct);
    }

    private IQueryable<SourceRow> Scope(Guid? receiptId, Guid? lineIdentityId)
    {
        var query = from source in db.PriceObservationSources.AsNoTracking()
                    join l in db.ReceiptLineVersions.AsNoTracking() on source.LineVersionId equals l.Id into lines
                    from line in lines.DefaultIfEmpty()
                    join r in db.ReceiptRevisions.AsNoTracking() on source.RevisionId equals r.Id into revisions
                    from revision in revisions.DefaultIfEmpty()
                    join p in db.CommercialProducts.AsNoTracking() on line.ProductId equals p.Id into products
                    from product in products.DefaultIfEmpty()
                    select new SourceRow
                    {
                        Source = source, ReceiptDate = (DateOnly?)revision.PurchaseDate, Printed = line.ManualDescription ?? line.RawText,
                        LineKind = (ReceiptLineKind?)line.Kind, StoreId = revision.StoreId,
                        ProductId = product.Status == CatalogStatus.Verified ? (Guid?)product.Id : null,
                        ProductName = product.Status == CatalogStatus.Verified ? product.CanonicalName : null,
                        MissingProduct = line.ProductId == null, MissingStore = revision.StoreId == null
                    };
        if (receiptId is { } receipt) query = query.Where(row => row.Source.ReceiptId == receipt);
        if (lineIdentityId is { } lineId) query = query.Where(row => row.Source.LineIdentityId == lineId);
        return query;
    }

    private async Task<PriceSourcesSummaryView> SummaryAsync(Guid? receiptId, Guid? lineIdentityId, CancellationToken ct)
    {
        var groups = await Scope(receiptId, lineIdentityId).Where(row => row.Source.Status != PriceSourceStatus.Withdrawn)
            .GroupBy(row => new { row.Source.Status, row.Source.Reason, row.MissingProduct, row.MissingStore })
            .Select(group => new { group.Key.Status, group.Key.Reason, group.Key.MissingProduct, group.Key.MissingStore, Count = group.Count() })
            .ToListAsync(ct);
        var sharing = await db.ContributionAuthorizations.AsNoTracking()
            .AnyAsync(row => row.Type == ContributionType.Price && row.ScopeId == null && row.IsCurrent && row.IsAuthorized, ct);
        var byStatus = groups.GroupBy(row => row.Status).OrderBy(group => group.Key)
            .Select(group => new PriceSourceStatusCount(group.Key.ToString(), group.Sum(row => row.Count))).ToArray();
        var byReason = groups.Where(row => row.Reason != null)
            .GroupBy(row => (row.Status, Reason: row.Reason!, Action: PriceSourceAdvice.For(row.Reason, row.MissingProduct, row.MissingStore)[0]))
            .OrderBy(group => group.Key.Status).ThenBy(group => group.Key.Reason, StringComparer.Ordinal).ThenBy(group => group.Key.Action, StringComparer.Ordinal)
            .Select(group => new PriceSourceReasonCount(group.Key.Status.ToString(), group.Key.Reason, group.Key.Action, group.Sum(row => row.Count))).ToArray();
        return new PriceSourcesSummaryView(sharing, byStatus.Sum(row => row.Count), byStatus, byReason);
    }

    private sealed class SourceRow
    {
        public required PriceObservationSource Source { get; init; }
        public DateOnly? ReceiptDate { get; init; }
        public string? Printed { get; init; }
        public ReceiptLineKind? LineKind { get; init; }
        public Guid? StoreId { get; init; }
        public Guid? ProductId { get; init; }
        public string? ProductName { get; init; }
        public bool MissingProduct { get; init; }
        public bool MissingStore { get; init; }
    }
}

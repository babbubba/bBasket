using System.Globalization;
using System.Text;
using bBasket.Api.Catalog;
using bBasket.Domain.Pricing;
using bBasket.Infrastructure.Persistence;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Market;

/// <summary>
/// Owner diagnostics of the workspace's price sources: filtered list with printed description and corrective action, summary by
/// status and reason, and the owner-triggered re-evaluation (same projection, same locks as a publication; it never grants consent).
/// The corrective action is computed from the stored reason and the current facts (<see cref="PriceSourceAdvice"/>).
/// </summary>
internal sealed class PriceSourceDiagnostics(BasketDbContext db, PrivateWriter writer, PriceProjection prices)
{
    private const int DefaultLimit = 50;
    public const int MaxReceipts = 100;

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
        var after = cursor is null ? ((DateOnly Day, Guid Id)?)null : ReadCursor(cursor);

        // The persistence filter scopes every table here to the caller's workspace: a workspace never sees another one's sources.
        var query = Scope(receiptId is { } one ? [one] : null, lineIdentityId);
        if (wanted is { } statusValue) query = query.Where(row => row.Source.Status == statusValue);
        if (reason is not null) query = query.Where(row => row.Source.Reason == reason);
        if (current == true) query = query.Where(row => row.Source.Status != PriceSourceStatus.Withdrawn);
        // Keyset on (receipt day desc, source id): both immutable, so a page never shifts while sources change status.
        if (after is { } position)
            query = query.Where(row => row.ReceiptDate < position.Day || row.ReceiptDate == position.Day && row.Source.Id.CompareTo(position.Id) > 0);
        var rows = await query.OrderByDescending(row => row.ReceiptDate).ThenBy(row => row.Source.Id).Take(take + 1).Select(row => new
        {
            row.Source.Id, row.Source.ReceiptId, row.Source.RevisionId, row.Source.LineIdentityId, row.Source.Status, row.Source.Reason,
            row.Source.RuleVersion, row.Source.UpdatedAt, row.ReceiptDate, row.Printed, row.LineKind, row.ProductId, row.ProductName,
            row.StoreId, row.MissingProduct, row.MissingStore, row.IdentityVerified,
            AuthorizationVersion = db.ContributionAuthorizations.Where(auth => auth.Id == row.Source.AuthorizationId).Select(auth => (long?)auth.Version).FirstOrDefault()
        }).ToListAsync(ct);
        var sharing = await SharingEnabledAsync(ct);
        var page = rows.Take(take).Select(row =>
        {
            var actions = PriceSourceAdvice.For(row.Reason, new PriceSourceAdviceFacts(row.MissingProduct, row.MissingStore, row.IdentityVerified, sharing));
            return new PriceSourceView(row.Id, row.ReceiptId, row.RevisionId, row.LineIdentityId, row.Status.ToString(), row.Reason, row.RuleVersion,
                row.AuthorizationVersion, row.Status == PriceSourceStatus.Published, row.UpdatedAt, row.ReceiptDate, row.Printed,
                row.LineKind.ToString(), row.ProductId, row.ProductName, row.StoreId, row.MissingProduct, row.MissingStore, actions[0], actions);
        }).ToArray();
        var next = rows.Count > take ? WriteCursor(page[^1].ReceiptDate!.Value, page[^1].Id) : null;
        // The summary describes the whole scope: it is computed once, with the first page.
        var summary = after is null ? await SummaryAsync(receiptId is { } scoped ? [scoped] : null, lineIdentityId, sharing, ct) : null;
        return new PriceSourcesView(page, next, summary);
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
            var result = receiptIds is null
                ? await prices.ReevaluateWorkspaceAsync(workspace, ct)
                : await prices.ReevaluateReceiptsAsync(workspace, receiptIds, ct);
            return new PriceSourcesReevaluateView(result.Evaluated, result.Changed,
                await SummaryAsync(receiptIds, null, await SharingEnabledAsync(ct), ct));
        }, ct);
    }

    private IQueryable<SourceRow> Scope(Guid[]? receiptIds, Guid? lineIdentityId)
    {
        var query = from source in db.PriceObservationSources.AsNoTracking()
                    join line in db.ReceiptLineVersions.AsNoTracking() on source.LineVersionId equals line.Id
                    join revision in db.ReceiptRevisions.AsNoTracking() on source.RevisionId equals revision.Id
                    join p in db.CommercialProducts.AsNoTracking() on line.ProductId equals p.Id into products
                    from product in products.DefaultIfEmpty()
                    join f in db.ProductFormats.AsNoTracking() on line.FormatId equals f.Id into formats
                    from format in formats.DefaultIfEmpty()
                    join s in db.Stores.AsNoTracking() on revision.StoreId equals s.Id into stores
                    from store in stores.DefaultIfEmpty()
                    join c in db.RetailChains.AsNoTracking() on store.ChainId equals c.Id into chains
                    from chain in chains.DefaultIfEmpty()
                    select new SourceRow
                    {
                        Source = source, ReceiptDate = revision.PurchaseDate, Printed = line.ManualDescription ?? line.RawText,
                        LineKind = line.Kind, StoreId = revision.StoreId,
                        ProductId = product.Status == CatalogStatus.Verified ? (Guid?)product.Id : null,
                        ProductName = product.Status == CatalogStatus.Verified ? product.CanonicalName : null,
                        MissingProduct = line.ProductId == null, MissingStore = revision.StoreId == null,
                        // What the projection checks now (PriceProjection.LockCatalogAsync): product, store with its chain, and format if any.
                        IdentityVerified = product != null && product.Status == CatalogStatus.Verified &&
                            store != null && store.IsVerified && chain != null && chain.Status == CatalogStatus.Verified &&
                            (line.FormatId == null || format != null && format.Status == CatalogStatus.Verified)
                    };
        if (receiptIds is not null) query = query.Where(row => receiptIds.Contains(row.Source.ReceiptId));
        if (lineIdentityId is { } lineId) query = query.Where(row => row.Source.LineIdentityId == lineId);
        return query;
    }

    private Task<bool> SharingEnabledAsync(CancellationToken ct) => db.ContributionAuthorizations.AsNoTracking()
        .AnyAsync(row => row.Type == ContributionType.Price && row.ScopeId == null && row.IsCurrent && row.IsAuthorized, ct);

    private async Task<PriceSourcesSummaryView> SummaryAsync(Guid[]? receiptIds, Guid? lineIdentityId, bool sharing, CancellationToken ct)
    {
        var groups = await Scope(receiptIds, lineIdentityId).Where(row => row.Source.Status != PriceSourceStatus.Withdrawn)
            .GroupBy(row => new { row.Source.Status, row.Source.Reason, row.MissingProduct, row.MissingStore, row.IdentityVerified })
            .Select(group => new
            {
                group.Key.Status, group.Key.Reason, group.Key.MissingProduct, group.Key.MissingStore, group.Key.IdentityVerified, Count = group.Count()
            })
            .ToListAsync(ct);
        var byStatus = groups.GroupBy(row => row.Status).OrderBy(group => group.Key)
            .Select(group => new PriceSourceStatusCount(group.Key.ToString(), group.Sum(row => row.Count))).ToArray();
        var byReason = groups.Where(row => row.Reason != null)
            .GroupBy(row => (row.Status, Reason: row.Reason!, Action: PriceSourceAdvice.For(row.Reason,
                new PriceSourceAdviceFacts(row.MissingProduct, row.MissingStore, row.IdentityVerified, sharing))[0]))
            .OrderBy(group => group.Key.Status).ThenBy(group => group.Key.Reason, StringComparer.Ordinal).ThenBy(group => group.Key.Action, StringComparer.Ordinal)
            .Select(group => new PriceSourceReasonCount(group.Key.Status.ToString(), group.Key.Reason, group.Key.Action, group.Sum(row => row.Count))).ToArray();
        return new PriceSourcesSummaryView(sharing, byStatus.Sum(row => row.Count), byStatus, byReason);
    }

    private static string WriteCursor(DateOnly day, Guid id)
        => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes($"{day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}|{id:N}"));

    private static (DateOnly Day, Guid Id) ReadCursor(string value)
    {
        if (value.Length <= 96)
        {
            try
            {
                var parts = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(value)).Split('|');
                if (parts.Length == 2 && DateOnly.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) &&
                    Guid.TryParseExact(parts[1], "N", out var id))
                    return (day, id);
            }
            catch (FormatException) { }
        }
        throw new CatalogApiException(422, "invalid_cursor");
    }

    private sealed class SourceRow
    {
        public required PriceObservationSource Source { get; init; }
        public DateOnly ReceiptDate { get; init; }
        public string? Printed { get; init; }
        public ReceiptLineKind LineKind { get; init; }
        public Guid? StoreId { get; init; }
        public Guid? ProductId { get; init; }
        public string? ProductName { get; init; }
        public bool MissingProduct { get; init; }
        public bool MissingStore { get; init; }
        public bool IdentityVerified { get; init; }
    }
}

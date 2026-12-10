using System.Data;
using System.Text.Json;
using bBasket.Api.Market;
using bBasket.Infrastructure.Imaging;
using bBasket.Infrastructure.Persistence;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace bBasket.Api.Receipts;

internal sealed class ReceiptHistory(BasketDbContext db, IOptionsMonitor<PricePublicationOptions> publication,
    ReceiptNormalizationOptions? normalization = null)
{
    internal static IQueryable<ReceiptRevision> ActiveRevisions(BasketDbContext db) =>
        from receipt in db.Receipts.AsNoTracking()
        join revision in db.ReceiptRevisions.AsNoTracking()
            on new { ReceiptId = receipt.Id, RevisionId = receipt.PublishedRevisionId }
            equals new { revision.ReceiptId, RevisionId = (Guid?)revision.Id }
        where receipt.Status == ReceiptStatus.Active
        select revision;

    internal async Task<ReceiptCollectionResponse> ListAsync(int? limit, string? cursor, CancellationToken ct)
    {
        var pageSize = limit is null ? 25 : ValidateLimit(limit.Value);
        var query = db.Receipts.AsNoTracking().Where(row => row.PublishedRevisionId.HasValue || row.WorkingDraftId.HasValue);
        if (cursor is not null)
        {
            var after = DecodeCursor(cursor);
            query = query.Where(row => row.CreatedAt < after.CreatedAt ||
                (row.CreatedAt == after.CreatedAt && row.Id.CompareTo(after.Id) < 0));
        }
        var rows = await query.OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
            .Take(pageSize + 1).Select(row => new
            {
                row.Id, row.Status, row.Version, row.PublishedRevisionId, row.WorkingDraftId, row.CreatedAt,
                DraftStatus = db.ReceiptDrafts.Where(draft => draft.Id == row.WorkingDraftId)
                    .Select(draft => (ReceiptDraftStatus?)draft.Status).SingleOrDefault(),
                Merchant = row.PublishedRevisionId.HasValue
                    ? db.ReceiptRevisions.Where(revision => revision.Id == row.PublishedRevisionId)
                        .Select(revision => revision.MerchantName).SingleOrDefault()
                    : db.ReceiptDrafts.Where(draft => draft.Id == row.WorkingDraftId)
                        .Select(draft => draft.MerchantName).SingleOrDefault(),
                Date = row.PublishedRevisionId.HasValue
                    ? db.ReceiptRevisions.Where(revision => revision.Id == row.PublishedRevisionId)
                        .Select(revision => (DateOnly?)revision.PurchaseDate).SingleOrDefault()
                    : db.ReceiptDrafts.Where(draft => draft.Id == row.WorkingDraftId)
                        .Select(draft => draft.PurchaseDate).SingleOrDefault()
            }).ToArrayAsync(ct);
        var items = rows.Take(pageSize).Select(row => new ReceiptListItem(row.Id, row.Version, row.Status.ToString(),
            row.PublishedRevisionId, row.WorkingDraftId, row.Merchant, row.Date, row.DraftStatus?.ToString())).ToArray();
        var next = rows.Length > pageSize
            ? WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(
                new ReceiptCursor(rows[pageSize - 1].CreatedAt, rows[pageSize - 1].Id))) : null;
        return new ReceiptCollectionResponse(items, next);
    }

    internal async Task<ReceiptHistoryResponse> HistoryAsync(Guid receiptId, int? limit, int? before, CancellationToken ct)
    {
        var pageSize = limit is null ? 25 : ValidateLimit(limit.Value);
        if (before is <= 0) throw new ReceiptApiException(400, "invalid_revision_cursor");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var receipt = await FindReceiptAsync(receiptId, ct);
        var rows = await db.ReceiptRevisions.AsNoTracking().Where(row => row.ReceiptId == receiptId &&
                (!before.HasValue || row.RevisionNumber < before))
            .OrderByDescending(row => row.RevisionNumber).Take(pageSize + 1).ToArrayAsync(ct);
        var items = rows.Take(pageSize).Select(row => new ReceiptRevisionSummary(row.Id, row.RevisionNumber,
            row.PreviousRevisionId, row.ReconciliationStatus.ToString(), row.PublishedAt, row.Reason)).ToArray();
        await transaction.CommitAsync(ct);
        return new ReceiptHistoryResponse(receipt.Id, receipt.Status.ToString(), receipt.PublishedRevisionId,
            items, rows.Length > pageSize ? rows[pageSize - 1].RevisionNumber : null);
    }

    internal async Task<ReceiptRevisionView> RevisionAsync(Guid receiptId, Guid revisionId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var receipt = await FindReceiptAsync(receiptId, ct);
        var revision = await db.ReceiptRevisions.AsNoTracking().SingleOrDefaultAsync(row => row.ReceiptId == receiptId &&
            row.Id == revisionId, ct) ?? throw new ReceiptApiException(404, "not_found");
        var snapshot = await ReceiptSnapshot.ReadAsync(db, receiptId, revisionId, published: true, ct);
        var lineage = await db.ReceiptLineage.AsNoTracking().Where(row => row.ReceiptId == receiptId && row.RevisionId == revisionId)
            .OrderBy(row => row.OldLineIdentityId).ThenBy(row => row.NewLineIdentityId).ToArrayAsync(ct);
        var stored = revision.PublishedFromDraftId is { } origin
            ? await db.ReceiptImages.AsNoTracking().Where(row => row.ReceiptId == receiptId && row.DraftId == origin)
                .OrderBy(row => row.PageIndex).Select(row => new { row.Id, row.PageIndex, row.Data.MimeType, row.Data.Bytes, row.Data.DerivedSha256 })
                .ToArrayAsync(ct) : [];
        var images = await ReceiptNormalizedImages.AttachAsync(db, normalization, stored.Select(row => (new ReceiptImageView(row.Id,
            row.PageIndex, row.MimeType, row.Bytes, "/api/v1/receipt-images/" + row.Id), row.DerivedSha256)).ToArray(), ct);
        var header = new ReceiptHeaderInput(revision.StoreId, revision.MerchantName, revision.MerchantAddress,
            revision.MerchantVatNumber, revision.ReceiptNumber, revision.PurchaseDate, revision.PurchaseTime,
            revision.TimeZone, revision.Currency, ReceiptInput.Format(revision.DeclaredTotal, 2));
        var trusted = publication.CurrentValue.TrustExtractedAmounts;
        // A published line whose evaluated net is not the amount it shows is held too (re-review N1), as in the projection.
        var adjusted = trusted ? [] : DiscountFacts.AdjustedLines(snapshot.Components);
        if (!trusted) adjusted.UnionWith(snapshot.Lines.Where(row => row.NetAmount != (row.ManualLineAmount ?? row.PrintedAmount)).Select(row => row.Id));
        var view = new ReceiptRevisionView(receiptId, receipt.Status.ToString(), receipt.PublishedRevisionId == revisionId,
            revisionId, revision.RevisionNumber, revision.PreviousRevisionId, revision.ReconciliationStatus.ToString(),
            revision.PublishedAt, revision.Reason, header, ReceiptInput.Format(revision.ComputedDue, 2)!,
            ReceiptInput.Format(revision.ComputedDue - revision.DeclaredTotal, 2)!,
            snapshot.Lines.Select(row => new ReceiptPublishedLine(ReceiptDraftLines.View(row, trusted, adjusted),
                ReceiptInput.Format(row.NetAmount, 2), ReceiptInput.Format(row.ComputedUnitPrice, 4))).ToArray(),
            images, snapshot.Payments.Select(row => new ReceiptPaymentView(row.Kind.ToString(),
                ReceiptInput.Format(row.AppliedAmount, 2)!, ReceiptInput.Format(row.Tendered, 2), ReceiptInput.Format(row.Change, 2))).ToArray(),
            lineage.Select(row => new ReceiptLineageInput(row.OldLineIdentityId, row.NewLineIdentityId,
                row.Relation.ToString(), row.Reason)).ToArray(), revision.PrintedMerchantHandle);
        await transaction.CommitAsync(ct);
        return view;
    }

    private async Task<Receipt> FindReceiptAsync(Guid receiptId, CancellationToken ct)
        => await db.Receipts.AsNoTracking().SingleOrDefaultAsync(row => row.Id == receiptId, ct)
            ?? throw new ReceiptApiException(404, "not_found");

    private static int ValidateLimit(int limit)
        => limit is > 0 and <= 50 ? limit : throw new ReceiptApiException(400, "invalid_receipt_page_size");

    private static ReceiptCursor DecodeCursor(string encoded)
    {
        if (encoded.Length > 192) throw new ReceiptApiException(400, "invalid_receipt_cursor");
        try
        {
            var cursor = JsonSerializer.Deserialize<ReceiptCursor>(WebEncoders.Base64UrlDecode(encoded));
            return cursor is not null && cursor.Id != Guid.Empty && cursor.CreatedAt.Offset == TimeSpan.Zero ? cursor
                : throw new ReceiptApiException(400, "invalid_receipt_cursor");
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            throw new ReceiptApiException(400, "invalid_receipt_cursor");
        }
    }

    private sealed record ReceiptCursor(DateTimeOffset CreatedAt, Guid Id);
}

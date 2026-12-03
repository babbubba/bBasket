using System.Text.Json.Serialization;
using bBasket.Api.Market;
using bBasket.Api.Receipts;
using bBasket.Api.Security;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

/// <summary>
/// One receipt of a store relink preview. Revision fields are null when the receipt has no published revision. <c>State</c>: Ready,
/// AlreadyLinked (the revision already has this store) or Pending with <c>PendingReason</c> (ReceiptVoided, WorkingDraftOpen,
/// NoPublishedRevision, StoreChainMismatch: the receipt is known to belong to another chain). <c>PossibleDuplicate</c> is true when,
/// with the new store, the receipt's duplicate fingerprint equals the one of other live receipts (<c>DuplicateReceiptIds</c>, at most 10):
/// the relink is still allowed, nothing is merged; the owner decides.
/// </summary>
internal sealed record StoreRelinkPreviewItem(Guid ReceiptId, Guid? RevisionId, int? RevisionNumber, DateOnly? PurchaseDate, string? MerchantName,
    Guid? CurrentStoreId, Guid? CurrentChainId, bool ChainChanges, int ProductLines, string State, string? PendingReason, bool Selectable,
    bool PossibleDuplicate, Guid[] DuplicateReceiptIds);

/// <summary>Preview of attaching a verified store to the explicitly chosen published receipts of the owner.</summary>
internal sealed record StoreRelinkPreviewView(Guid StoreId, Guid ChainId, StoreRelinkPreviewItem[] Receipts);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record StoreRelinkSelectionInput(Guid? ReceiptId, Guid? ExpectedRevisionId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record StoreRelinkInput(Guid? StoreId, StoreRelinkSelectionInput[]? Selections);

internal sealed record StoreRelinkReceiptResult(Guid ReceiptId, Guid RevisionId, int RevisionNumber, bool NoOp);

internal sealed record StoreRelinkResultView(Guid StoreId, StoreRelinkReceiptResult[] Receipts);

/// <summary>
/// Owner side of «this published receipt belongs to that store» (X4.04). The selection is always explicit (receipt ids, never "every
/// receipt of a chain"). Confirming publishes a new non-economic revision per receipt, reason <c>store-relink</c> (shared
/// <see cref="NonEconomicRevision"/> publisher): same amounts, lines, line identities and printed evidence, only the store (and so the
/// duplicate fingerprint) differs; the price sources of the receipt are then withdrawn and evaluated again for the new revision. A store
/// of another known chain is refused (<see cref="StoreChainRule"/>). A retry is a no-op. Other workspaces never see these receipts (404).
/// </summary>
internal sealed class StoreRelink(BasketDbContext db, PrivateWriter writer, PriceProjection prices, RequestActor actor, TimeProvider clock)
{
    public const string Reason = "store-relink";
    private const int MaxReceipts = 50;

    public async Task<StoreRelinkPreviewView> PreviewAsync(Guid storeId, Guid[] receiptIds, CancellationToken ct)
    {
        var receipts = Selection(receiptIds);
        // The receipts are read first: a receipt of another workspace is 404 whatever store is asked for.
        var rows = await db.Receipts.AsNoTracking().Where(row => receipts.Contains(row.Id)).ToArrayAsync(ct);
        if (rows.Length != receipts.Length) throw new CatalogApiException(404, "not_found");
        var store = await db.Stores.AsNoTracking().Where(row => row.Id == storeId && row.IsVerified)
            .Select(row => new { row.Id, row.ChainId }).SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(422, "invalid_receipt_store");
        var items = new List<StoreRelinkPreviewItem>();
        foreach (var receipt in rows.OrderBy(row => row.Id))
        {
            if (receipt.PublishedRevisionId is not { } revisionId)
            {
                items.Add(new StoreRelinkPreviewItem(receipt.Id, null, null, null, null, null, null, false, 0, "Pending", "NoPublishedRevision", false,
                    false, []));
                continue;
            }
            var revision = await db.ReceiptRevisions.AsNoTracking().SingleAsync(row => row.Id == revisionId, ct);
            Guid? currentChain = revision.StoreId is { } current
                ? await db.Stores.AsNoTracking().Where(row => row.Id == current).Select(row => (Guid?)row.ChainId).SingleOrDefaultAsync(ct) : null;
            var lines = await db.ReceiptLineVersions.AsNoTracking().CountAsync(row => row.IsPublished && row.SnapshotId == revisionId && row.Kind == ReceiptLineKind.Product, ct);
            var mismatch = revision.StoreId != storeId && await StoreChainRule.MismatchAsync(db, store.ChainId, revision.StoreId, revision.MerchantName, ct);
            var (state, reason) = receipt.Status == ReceiptStatus.Voided ? ("Pending", "ReceiptVoided")
                : receipt.WorkingDraftId is not null ? ("Pending", "WorkingDraftOpen")
                : revision.StoreId == storeId ? ("AlreadyLinked", null)
                : mismatch ? ("Pending", "StoreChainMismatch") : ("Ready", (string?)null);
            // The fingerprint the new revision would have, checked with the duplicate rule of the receipt workflow (nothing is merged).
            var duplicates = state == "Ready" && Fingerprint(revision, storeId) is { } print
                ? await ReceiptWorkflow.DuplicateCandidates(db, receipt.Id, print).OrderBy(row => row.CreatedAt).ThenBy(row => row.Id)
                    .Select(row => row.Id).Take(10).ToArrayAsync(ct)
                : [];
            items.Add(new StoreRelinkPreviewItem(receipt.Id, revisionId, revision.RevisionNumber, revision.PurchaseDate, revision.MerchantName,
                revision.StoreId, currentChain, currentChain is { } chain && chain != store.ChainId, lines, state, reason, state == "Ready",
                duplicates.Length > 0, duplicates));
        }
        return new StoreRelinkPreviewView(store.Id, store.ChainId, items.ToArray());
    }

    public Task<StoreRelinkResultView> RelinkAsync(StoreRelinkInput input, CancellationToken ct)
    {
        if (input.StoreId is not { } storeId || storeId == Guid.Empty) throw new CatalogApiException(422, "invalid_receipt_store");
        var selections = input.Selections ?? [];
        if (selections.Length is 0 or > MaxReceipts || selections.Any(row => row.ReceiptId is null || row.ReceiptId == Guid.Empty ||
                row.ExpectedRevisionId is null || row.ExpectedRevisionId == Guid.Empty) ||
            selections.GroupBy(row => row.ReceiptId).Any(group => group.Count() > 1))
            throw new CatalogApiException(422, "invalid_relink_selection");
        return writer.RunAsync(async () =>
        {
            await prices.LockReceiptPublicationAsync(writer.Workspace, ct);
            // The store row is locked so it cannot be suspended while we link it.
            if (await CatalogRecordSql.LockAsync(db, ProposalTargetType.Store, storeId, exclusive: false, ct) != CatalogStatus.Verified)
                throw new CatalogApiException(422, "invalid_receipt_store");
            var chainId = await db.Stores.AsNoTracking().Where(row => row.Id == storeId).Select(row => row.ChainId).SingleAsync(ct);
            var results = new List<StoreRelinkReceiptResult>();
            foreach (var selection in selections.OrderBy(row => row.ReceiptId))
                results.Add(await RelinkReceiptAsync(storeId, chainId, selection.ReceiptId!.Value, selection.ExpectedRevisionId!.Value, ct));
            return new StoreRelinkResultView(storeId, results.ToArray());
        }, ct);
    }

    private async Task<StoreRelinkReceiptResult> RelinkReceiptAsync(Guid storeId, Guid chainId, Guid receiptId, Guid expectedRevisionId, CancellationToken ct)
    {
        var workspace = writer.Workspace;
        var receipt = await db.Receipts.FromSqlInterpolated($"""
            SELECT * FROM personal.receipts WHERE workspace_id = {workspace} AND id = {receiptId} FOR UPDATE
            """).SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(404, "not_found");
        if (receipt.Status == ReceiptStatus.Voided) throw new CatalogApiException(409, "receipt_voided");
        var current = receipt.PublishedRevisionId ?? throw new CatalogApiException(409, "published_revision_required");
        var prior = await db.ReceiptRevisions.AsNoTracking().SingleAsync(row => row.Id == current && row.ReceiptId == receiptId, ct);

        if (expectedRevisionId != current)
        {
            // A retry after the relink committed: the current revision is the store relink of the revision the caller saw.
            if (prior.Reason == Reason && prior.StoreId == storeId && prior.PreviousRevisionId == expectedRevisionId)
                return new StoreRelinkReceiptResult(receiptId, current, prior.RevisionNumber, true);
            throw new CatalogApiException(412, "stale_revision");
        }
        if (prior.StoreId == storeId) return new StoreRelinkReceiptResult(receiptId, current, prior.RevisionNumber, true);
        if (receipt.WorkingDraftId is not null) throw new CatalogApiException(409, "working_draft_open");
        if (await StoreChainRule.MismatchAsync(db, chainId, prior.StoreId, prior.MerchantName, ct))
            throw new CatalogApiException(422, StoreChainRule.MismatchCode, new Dictionary<string, object?> { ["receiptId"] = receiptId });

        // Only the store changes; the publisher recomputes the duplicate fingerprint (scoped by store) from the new header.
        var published = await NonEconomicRevision.PublishAsync(db, prices, actor.UserId, clock.GetUtcNow(), receipt, prior, Reason,
            header: revision => revision.StoreId = storeId, lines: null, ct);
        return new StoreRelinkReceiptResult(receiptId, published.Revision.Id, published.Revision.RevisionNumber, false);
    }

    private static string? Fingerprint(ReceiptRevision revision, Guid storeId)
        => ReceiptFingerprint.For(storeId, revision.MerchantName, revision.MerchantAddress, revision.PurchaseDate, revision.ReceiptNumber,
            revision.DeclaredTotal, revision.Currency);

    private static Guid[] Selection(Guid[] ids)
    {
        if (ids.Length is 0 or > MaxReceipts || ids.Any(id => id == Guid.Empty)) throw new CatalogApiException(422, "invalid_relink_selection");
        return ids.Distinct().Order().ToArray();
    }
}

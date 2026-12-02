using System.Text.Json.Serialization;
using bBasket.Api.Market;
using bBasket.Api.Receipts;
using bBasket.Api.Security;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

internal sealed record StoreRelinkPreviewItem(Guid ReceiptId, Guid RevisionId, int RevisionNumber, DateOnly PurchaseDate, string? MerchantName,
    Guid? CurrentStoreId, Guid? CurrentChainId, bool ChainChanges, int ProductLines, string State, string? PendingReason, bool Selectable);

/// <summary>
/// Preview of attaching a verified store to the explicitly chosen published receipts of the owner. <c>State</c>: Ready, AlreadyLinked
/// (the revision already has this store) or Pending with a reason (ReceiptVoided, WorkingDraftOpen, NoPublishedRevision).
/// </summary>
internal sealed record StoreRelinkPreviewView(Guid StoreId, Guid ChainId, StoreRelinkPreviewItem[] Receipts);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record StoreRelinkSelectionInput(Guid? ReceiptId, Guid? ExpectedRevisionId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record StoreRelinkInput(Guid? StoreId, StoreRelinkSelectionInput[]? Selections);

internal sealed record StoreRelinkReceiptResult(Guid ReceiptId, Guid RevisionId, int RevisionNumber, bool NoOp);

internal sealed record StoreRelinkResultView(Guid StoreId, StoreRelinkReceiptResult[] Receipts);

/// <summary>
/// Owner side of «this published receipt belongs to that store» (X4.04). The selection is always explicit (receipt ids, never "every
/// receipt of a chain"). Confirming publishes a new non-economic revision per receipt, reason <c>store-relink</c>: same amounts, lines,
/// line identities and printed evidence, only the store differs; the price sources of the receipt are then withdrawn and evaluated
/// again for the new revision. A retry is a no-op. Other workspaces never see these receipts (404).
/// </summary>
internal sealed class StoreRelink(BasketDbContext db, PrivateWriter writer, PriceProjection prices, RequestActor actor, TimeProvider clock)
{
    public const string Reason = "store-relink";
    private const int MaxReceipts = 50;

    public async Task<StoreRelinkPreviewView> PreviewAsync(Guid storeId, Guid[] receiptIds, CancellationToken ct)
    {
        var receipts = Selection(receiptIds);
        var store = await db.Stores.AsNoTracking().Where(row => row.Id == storeId && row.IsVerified)
            .Select(row => new { row.Id, row.ChainId }).SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(422, "invalid_receipt_store");
        var rows = await db.Receipts.AsNoTracking().Where(row => receipts.Contains(row.Id)).ToArrayAsync(ct);
        var items = new List<StoreRelinkPreviewItem>();
        foreach (var receiptId in receipts)
        {
            var receipt = rows.SingleOrDefault(row => row.Id == receiptId) ?? throw new CatalogApiException(404, "not_found");
            if (receipt.PublishedRevisionId is not { } revisionId)
            {
                items.Add(new StoreRelinkPreviewItem(receiptId, Guid.Empty, 0, default, null, null, null, false, 0, "Pending", "NoPublishedRevision", false));
                continue;
            }
            var revision = await db.ReceiptRevisions.AsNoTracking().SingleAsync(row => row.Id == revisionId, ct);
            Guid? currentChain = revision.StoreId is { } current
                ? await db.Stores.AsNoTracking().Where(row => row.Id == current).Select(row => (Guid?)row.ChainId).SingleOrDefaultAsync(ct) : null;
            var lines = await db.ReceiptLineVersions.AsNoTracking().CountAsync(row => row.IsPublished && row.SnapshotId == revisionId && row.Kind == ReceiptLineKind.Product, ct);
            var (state, reason) = receipt.Status == ReceiptStatus.Voided ? ("Pending", "ReceiptVoided")
                : receipt.WorkingDraftId is not null ? ("Pending", "WorkingDraftOpen")
                : revision.StoreId == storeId ? ("AlreadyLinked", null) : ("Ready", (string?)null);
            items.Add(new StoreRelinkPreviewItem(receiptId, revisionId, revision.RevisionNumber, revision.PurchaseDate, revision.MerchantName,
                revision.StoreId, currentChain, currentChain is { } chain && chain != store.ChainId, lines, state, reason, state == "Ready"));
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
            // Verified stores are global and immutable in identity; the row is locked so it cannot be unverified while we link it.
            if (await CatalogRecordSql.LockAsync(db, ProposalTargetType.Store, storeId, exclusive: false, ct) != CatalogStatus.Verified)
                throw new CatalogApiException(422, "invalid_receipt_store");
            var results = new List<StoreRelinkReceiptResult>();
            foreach (var selection in selections.OrderBy(row => row.ReceiptId))
                results.Add(await RelinkReceiptAsync(storeId, selection.ReceiptId!.Value, selection.ExpectedRevisionId!.Value, ct));
            return new StoreRelinkResultView(storeId, results.ToArray());
        }, ct);
    }

    private async Task<StoreRelinkReceiptResult> RelinkReceiptAsync(Guid storeId, Guid receiptId, Guid expectedRevisionId, CancellationToken ct)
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

        var now = clock.GetUtcNow();
        var snapshot = await ReceiptSnapshot.ReadAsync(db, receiptId, prior.Id, published: true, ct);
        // The duplicate fingerprint is scoped by store (or printed name and address), so it follows the new store.
        var fingerprint = ReceiptFingerprint.For(new ReceiptDraft
        {
            StoreId = storeId, MerchantName = prior.MerchantName, MerchantAddress = prior.MerchantAddress, PurchaseDate = prior.PurchaseDate,
            ReceiptNumber = prior.ReceiptNumber, DeclaredTotal = prior.DeclaredTotal, Currency = prior.Currency
        }) ?? prior.FiscalFingerprint;
        var revision = new ReceiptRevision
        {
            Id = Guid.NewGuid(), WorkspaceId = workspace, ReceiptId = receiptId, PreviousRevisionId = prior.Id,
            PublishedFromDraftId = prior.PublishedFromDraftId, RevisionNumber = prior.RevisionNumber + 1, PublishedByUserId = actor.UserId,
            PublishedAt = now, Reason = Reason, ReconciliationStatus = prior.ReconciliationStatus, StoreId = storeId,
            MerchantName = prior.MerchantName, MerchantAddress = prior.MerchantAddress, MerchantVatNumber = prior.MerchantVatNumber,
            ReceiptNumber = prior.ReceiptNumber, PurchaseDate = prior.PurchaseDate, PurchaseTime = prior.PurchaseTime, TimeZone = prior.TimeZone,
            Currency = prior.Currency, DeclaredTotal = prior.DeclaredTotal, ComputedDue = prior.ComputedDue, FiscalFingerprint = fingerprint
        };
        db.ReceiptRevisions.Add(revision);
        await db.SaveChangesAsync(ct);
        // Same lines, line identities, amounts, payments and printed evidence: only the store of the revision changes.
        var copied = snapshot.CopyTo(db, revision.Id, published: true, evaluated: null);
        await db.SaveChangesAsync(ct);
        // The previous revision's price sources are withdrawn and the new revision's lines are evaluated with the new store.
        await prices.RevisionPublishedAsync(revision, copied, now, ct);
        receipt.PublishedRevisionId = revision.Id;
        receipt.Version++;
        db.ReceiptLifecycleAudits.Add(new ReceiptLifecycleAudit
        {
            Id = Guid.NewGuid(), WorkspaceId = workspace, ReceiptId = receiptId, ActorId = actor.UserId, RevisionId = revision.Id,
            ReceiptVersion = receipt.Version, Action = ReceiptLifecycleAction.Relinked, Reason = Reason, CreatedAt = now
        });
        return new StoreRelinkReceiptResult(receiptId, revision.Id, revision.RevisionNumber, false);
    }

    private static Guid[] Selection(Guid[] ids)
    {
        if (ids.Length is 0 or > MaxReceipts || ids.Any(id => id == Guid.Empty)) throw new CatalogApiException(422, "invalid_relink_selection");
        return ids.Distinct().Order().ToArray();
    }
}

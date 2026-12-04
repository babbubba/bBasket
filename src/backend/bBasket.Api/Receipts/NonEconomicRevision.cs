using bBasket.Api.Market;
using bBasket.Infrastructure.Persistence;

namespace bBasket.Api.Receipts;

/// <summary>
/// Publisher of a non-economic revision of a published receipt (catalog relink of lines, store relink): a clone of the current revision
/// with the same lines, line identities, amounts, payments and printed evidence; only what the caller's mutators change differs. When the
/// header changes, the duplicate fingerprint is recomputed from the new header. The price sources of the previous revision are withdrawn
/// and the new revision's product lines evaluated; the receipt pointer moves and a <c>Relinked</c> lifecycle audit records the reason.
/// The caller holds the receipt row lock and the publication locks.
/// </summary>
internal static class NonEconomicRevision
{
    internal sealed record Published(ReceiptRevision Revision, ReceiptLineVersion[] Lines);

    public static async Task<Published> PublishAsync(BasketDbContext db, PriceProjection prices, Guid actorId, DateTimeOffset now, Receipt receipt,
        ReceiptRevision prior, string reason, Action<ReceiptRevision>? header, Action<ReceiptRevision, ReceiptLineVersion[]>? lines, CancellationToken ct)
    {
        var snapshot = await ReceiptSnapshot.ReadAsync(db, receipt.Id, prior.Id, published: true, ct);
        var revision = new ReceiptRevision
        {
            Id = Guid.NewGuid(), WorkspaceId = prior.WorkspaceId, ReceiptId = receipt.Id, PreviousRevisionId = prior.Id,
            PublishedFromDraftId = prior.PublishedFromDraftId, RevisionNumber = prior.RevisionNumber + 1, PublishedByUserId = actorId,
            PublishedAt = now, Reason = reason, ReconciliationStatus = prior.ReconciliationStatus, StoreId = prior.StoreId,
            MerchantName = prior.MerchantName, MerchantAddress = prior.MerchantAddress, MerchantVatNumber = prior.MerchantVatNumber,
            ReceiptNumber = prior.ReceiptNumber, PurchaseDate = prior.PurchaseDate, PurchaseTime = prior.PurchaseTime, TimeZone = prior.TimeZone,
            Currency = prior.Currency, DeclaredTotal = prior.DeclaredTotal, ComputedDue = prior.ComputedDue, FiscalFingerprint = prior.FiscalFingerprint
        };
        if (header is not null)
        {
            header(revision);
            // The fingerprint follows the new header, null included (a header that no longer identifies a document has none).
            revision.FiscalFingerprint = Fingerprint(revision, revision.StoreId);
        }
        db.ReceiptRevisions.Add(revision);
        await db.SaveChangesAsync(ct);
        var copied = snapshot.CopyTo(db, revision.Id, published: true, evaluated: null);
        lines?.Invoke(revision, copied);
        await db.SaveChangesAsync(ct);
        await prices.RevisionPublishedAsync(revision, copied, now, ct);
        receipt.PublishedRevisionId = revision.Id;
        receipt.Version++;
        db.ReceiptLifecycleAudits.Add(new ReceiptLifecycleAudit
        {
            Id = Guid.NewGuid(), WorkspaceId = prior.WorkspaceId, ReceiptId = receipt.Id, ActorId = actorId, RevisionId = revision.Id,
            ReceiptVersion = receipt.Version, Action = ReceiptLifecycleAction.Relinked, Reason = reason, CreatedAt = now
        });
        return new Published(revision, copied);
    }

    /// <summary>The duplicate fingerprint of a revision header with the given store (the same rule as a draft's).</summary>
    public static string? Fingerprint(ReceiptRevision revision, Guid? storeId)
        => ReceiptFingerprint.For(storeId, revision.MerchantName, revision.MerchantAddress, revision.PurchaseDate, revision.ReceiptNumber,
            revision.DeclaredTotal, revision.Currency);
}

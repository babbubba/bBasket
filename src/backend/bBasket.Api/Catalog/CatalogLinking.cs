using bBasket.Api.Security;
using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Resolution;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

/// <summary>
/// Shared rules of the line to catalog link: which canonical product and format an approved proposal stands for, when a
/// format applies to a line, and the automatic link of open drafts after an approval. Nothing here reads or writes another
/// workspace than the one passed in.
/// </summary>
internal static class CatalogLinking
{
    internal static readonly ReceiptDraftStatus[] OpenDraft = [ReceiptDraftStatus.Draft, ReceiptDraftStatus.NeedsReview, ReceiptDraftStatus.Failed];

    /// <summary>The approved product proposals of a bundle with their canonical product, unique format and approved aliases.</summary>
    public static async Task<RelinkTarget[]> TargetsAsync(BasketDbContext db, Guid workspaceId, Guid bundleId, CancellationToken ct)
    {
        var items = await db.CatalogProposals.IgnoreQueryFilters().AsNoTracking().Where(row => row.WorkspaceId == workspaceId &&
            row.BundleId == bundleId && row.Status == ProposalStatus.Approved && row.ApprovedCanonicalId != null).ToArrayAsync(ct);
        var result = new List<RelinkTarget>();
        foreach (var product in items.Where(row => row.TargetType == ProposalTargetType.CommercialProduct))
        {
            var productId = product.ApprovedCanonicalId!.Value;
            bool Mine(PayloadRef reference) => reference.Key == product.LocalKey || reference.Id == productId;
            var status = await db.CommercialProducts.AsNoTracking().Where(row => row.Id == productId).Select(row => (CatalogStatus?)row.Status)
                .SingleOrDefaultAsync(ct);
            var formatIds = items.Where(row => row.TargetType == ProposalTargetType.ProductFormat &&
                Mine(((FormatPayload)ProposalPayloads.Deserialize(row.TargetType, row.PayloadJson)).Product)).Select(row => row.ApprovedCanonicalId!.Value).ToArray();
            Guid? formatId = formatIds.Length == 1 ? formatIds[0] : null;
            var format = formatId is { } id ? await db.ProductFormats.AsNoTracking().Where(row => row.Id == id && row.ProductId == productId)
                .SingleOrDefaultAsync(ct) : null;
            var aliasIds = items.Where(row => row.TargetType == ProposalTargetType.GlobalReceiptAlias &&
                Mine(((AliasPayload)ProposalPayloads.Deserialize(row.TargetType, row.PayloadJson)).Product)).Select(row => row.ApprovedCanonicalId!.Value).ToArray();
            var aliases = await db.GlobalReceiptAliases.AsNoTracking().Where(row => aliasIds.Contains(row.Id) && row.ProductId == productId &&
                row.Status == CatalogStatus.Verified).ToArrayAsync(ct);
            result.Add(new RelinkTarget(product.Id, bundleId, product.LocalKey, productId, status == CatalogStatus.Verified, format?.Id, format?.ValidFrom,
                format?.ValidTo, format?.Status == CatalogStatus.Verified,
                format is null ? null : new PackShape(format.NetQuantity, format.NetUnit, format.DrainedQuantity, format.DrainedUnit, format.PackCount,
                    format.QuantityPerPiece), format?.NetUnit, format?.NetQuantity, aliases));
        }
        return result.ToArray();
    }

    /// <summary>The target's format when it is valid at the purchase date and the printed text does not contradict its pack.</summary>
    public static Guid? FormatFor(RelinkTarget target, DateOnly? date, string normalizedText)
    {
        if (target.FormatId is not { } format || !target.FormatVerified || date is not { } day) return null;
        if (target.FormatFrom > day || (target.FormatTo is { } to && day >= to)) return null;
        if (target.Pack is { } pack && PrintedFormatParser.Compare(PrintedFormatParser.Parse(normalizedText), pack) == PrintedFormatMatch.Conflicts)
            return null;
        return format;
    }

    /// <summary>
    /// The identity text of the line (line-text-v2): the owner's description or the printed one, always without the economic tail
    /// (prices, VAT rate and letter). The resolution step looks aliases up with it; an alias written with a price never matches again.
    /// </summary>
    public static string LineText(ReceiptLineVersion line) => ReceiptLineText.IdentityText(line) ?? "";

    /// <summary>The text a new alias is written with: the printed description without its economic tail, never an owner's rename.</summary>
    public static string AliasText(ReceiptLineVersion line) => ReceiptLineText.PrintedDescription(line) ?? LineText(line);

    /// <summary>Sets the canonical product (and format when one applies) on a line; an existing format is kept when none applies.</summary>
    public static void Apply(ReceiptLineVersion line, RelinkTarget target, Guid? format)
    {
        line.ProductId = target.ProductId;
        line.ProposalId = target.ProposalId;
        line.ResolutionSource = ValueOrigin.Manual;
        if (format is null) return;
        line.FormatId = format;
        line.FormatNetQuantity = target.FormatNetQuantity;
        line.FormatNetUnit = target.FormatNetUnit;
    }

    /// <summary>
    /// After an approval: open drafts of the proposing workspace whose lines reference an approved product proposal exactly get the
    /// canonical product and format, under the draft row lock, with a draft version bump and an audited link event. Lines already
    /// resolved to another product are left alone. Other workspaces are never read.
    /// </summary>
    public static async Task AutoLinkAsync(BasketDbContext db, Guid workspaceId, Guid bundleId, Guid actorId, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var target in await TargetsAsync(db, workspaceId, bundleId, ct))
        {
            if (!target.ProductVerified) continue;
            var lines = await db.ReceiptLineVersions.IgnoreQueryFilters().Where(row => row.WorkspaceId == workspaceId && !row.IsPublished &&
                row.ProposalId == target.ProposalId && (row.ProductId == null || row.ProductId == target.ProductId)).ToListAsync(ct);
            foreach (var group in lines.GroupBy(row => row.SnapshotId))
            {
                var draftId = group.Key;
                await db.Database.ExecuteSqlAsync($"SELECT 1 FROM personal.receipt_drafts WHERE id = {draftId} AND workspace_id = {workspaceId} FOR UPDATE", ct);
                var draft = await db.ReceiptDrafts.IgnoreQueryFilters().SingleOrDefaultAsync(row => row.Id == draftId && row.WorkspaceId == workspaceId, ct);
                var receipt = draft is null ? null : await db.Receipts.IgnoreQueryFilters().SingleOrDefaultAsync(row => row.Id == draft.ReceiptId &&
                    row.WorkspaceId == workspaceId, ct);
                if (draft is null || receipt is null || receipt.Status == ReceiptStatus.Voided || receipt.WorkingDraftId != draft.Id ||
                    !OpenDraft.Contains(draft.Status)) continue;
                var changed = false;
                foreach (var line in group)
                {
                    var format = FormatFor(target, draft.PurchaseDate, AliasNormalizer.Normalize(LineText(line)));
                    if (line.ProductId == target.ProductId && (format is null || line.FormatId == format)) continue;
                    Apply(line, target, format);
                    changed = true;
                    db.CatalogLinkEvents.Add(new CatalogLinkEvent
                    {
                        Id = Guid.NewGuid(), WorkspaceId = workspaceId, ReceiptId = line.ReceiptId, SnapshotId = draft.Id, IsPublished = false,
                        LineIdentityId = line.LineIdentityId, ProposalId = target.ProposalId, BundleId = bundleId, Action = CatalogLinkAction.AutoLinked,
                        ProductId = target.ProductId, FormatId = line.FormatId, Reason = "proposal-approved", ActorId = actorId, CreatedAt = now
                    });
                }
                if (!changed) continue;
                draft.Version++;
                draft.UpdatedAt = now;
            }
        }
    }
}

using bBasket.Api.Market;
using bBasket.Api.Receipts;
using bBasket.Api.Security;
using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Resolution;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

/// <summary>
/// Owner side of the line to catalog link: link a draft line to a proposal (or create the proposal from the line), then,
/// after approval, relink published revisions through an explicit, previewed, owner-only bulk operation. Every read and write
/// is scoped to the caller's workspace by the persistence filter; a curator has no route to any of it.
/// </summary>
internal sealed class CatalogRelink(BasketDbContext db, PrivateWriter writer, ProposalService proposals, PriceProjection prices,
    RequestActor actor, TimeProvider clock)
{
    private const string RelinkReason = "catalog-relink";
    private const int MaxSelections = 200;

    // ---- Draft line links ----------------------------------------------------------------------------------------

    public Task<LineLinkView> LinkAsync(LineLinkInput input, CancellationToken ct)
    {
        if (input.ReceiptId is not { } receipt || input.DraftId is not { } draft || input.LineIdentityId is not { } line ||
            input.ExpectedDraftVersion is not { } expected) throw new CatalogApiException(422, "invalid_line_link");
        return writer.RunAsync(() => LinkCoreAsync(receipt, draft, line, input.ProposalId, expected, "manual", ct), ct);
    }

    /// <summary>Creates the private proposal bundle for an unknown draft line (deduplicated in the workspace) and links the line to it.</summary>
    public Task<(FromLineView View, bool Created)> FromLineAsync(FromLineInput input, CancellationToken ct)
    {
        if (input.ReceiptId is not { } receiptId || input.DraftId is not { } draftId || input.LineIdentityId is not { } lineId ||
            input.ExpectedDraftVersion is not { } expected || input.Suggestion is not { } suggestion) throw new CatalogApiException(422, "invalid_line_link");
        return writer.RunAsync(async () =>
        {
            var (_, draft) = await LockDraftAsync(receiptId, draftId, expected, ct);
            var line = await db.ReceiptLineVersions.AsNoTracking().SingleOrDefaultAsync(row => row.ReceiptId == receiptId && row.DraftId == draftId &&
                row.LineIdentityId == lineId, ct) ?? throw new CatalogApiException(404, "unknown_receipt_line");
            var description = RetailerText.Optional(CatalogLinking.AliasText(line), 160);
            var items = await BuildItemsAsync(draft, line, description, suggestion, ct);
            var (bundle, created) = await proposals.CreateAsync(new ProposalBundleInput(items), ct);
            var productProposal = bundle.Items.First(item => item.Type == nameof(ProposalTargetType.CommercialProduct)).Id;
            var link = await LinkCoreAsync(receiptId, draftId, lineId, productProposal, expected, "from-line", ct,
                includeEquivalent: input.IncludeEquivalent ?? true);
            return (new FromLineView(bundle, link), created);
        }, ct);
    }

    private async Task<ProposalItemInput[]> BuildItemsAsync(ReceiptDraft draft, ReceiptLineVersion line, string? description,
        ProductSuggestionInput suggestion, CancellationToken ct)
    {
        var name = RetailerText.Required(suggestion.Name, 240);
        var items = new List<ProposalItemInput>();
        string? brandKey = null;
        Guid? brandId = suggestion.BrandId;
        if (brandId is null && RetailerText.Optional(suggestion.BrandHint, 200) is { } hint)
        {
            var key = RetailerText.Key(hint, 200) ?? throw new CatalogApiException(422, "invalid_catalog_text");
            var known = await db.Brands.AsNoTracking().Where(row => row.NormalizedName == key && row.Status == CatalogStatus.Verified)
                .Select(row => row.Id).Take(2).ToArrayAsync(ct);
            if (known.Length == 1) brandId = known[0];
            else
            {
                brandKey = "brand";
                items.Add(new ProposalItemInput("brand", nameof(ProposalTargetType.Brand), Name: hint));
            }
        }

        items.Add(new ProposalItemInput("product", nameof(ProposalTargetType.CommercialProduct), Name: name,
            Variant: RetailerText.Optional(suggestion.Variant, 120), BrandKey: brandKey, BrandId: brandKey is null ? brandId : null,
            MerchandiseProductId: suggestion.MerchandiseProductId, Evidence: new ProposalEvidenceInput(EvidenceKinds.ReceiptLine, line.LineIdentityId)));

        PackShape? pack = null;
        if (RetailerText.Optional(suggestion.FormatHint, 80) is { } formatHint &&
            PrintedFormatParser.Parse(AliasNormalizer.Normalize(formatHint)).FirstOrDefault() is { } signal)
        {
            var unit = signal.Dimension == PrintedDimension.Mass ? "g" : "ml";
            items.Add(new ProposalItemInput("format", nameof(ProposalTargetType.ProductFormat), ProductKey: "product", NetQuantity: signal.Total,
                NetUnit: unit, PackCount: signal.Count, QuantityPerPiece: signal.Piece, SaleUnit: "pz", ValidFrom: draft.PurchaseDate));
            pack = new PackShape(signal.Total, unit, null, null, signal.Count, signal.Piece);
        }

        // The printed line text becomes an alias when the receipt's store tells the chain and the text does not contradict the pack.
        var chain = draft.StoreId is { } store
            ? await db.Stores.AsNoTracking().Where(row => row.Id == store && row.IsVerified).Select(row => (Guid?)row.ChainId).SingleOrDefaultAsync(ct) : null;
        if (chain is { } chainId && description is not null)
        {
            var normalized = AliasNormalizer.Normalize(description);
            var conflicts = pack is { } known && PrintedFormatParser.Compare(PrintedFormatParser.Parse(normalized), known) == PrintedFormatMatch.Conflicts;
            if (!AliasNormalizer.IsGeneric(normalized) && !conflicts)
                items.Add(new ProposalItemInput("alias", nameof(ProposalTargetType.GlobalReceiptAlias), ChainId: chainId,
                    PrintedCode: RetailerText.Optional(line.PrintedCode, 96), RawExample: description, ProductKey: "product",
                    FormatKey: pack is null ? null : "format", ValidFrom: draft.PurchaseDate));
        }
        return items.ToArray();
    }

    internal async Task<LineLinkView> LinkCoreAsync(Guid receiptId, Guid draftId, Guid lineIdentityId, Guid? proposalId, long expected,
        string how, CancellationToken ct, bool includeEquivalent = false)
    {
        var (_, draft) = await LockDraftAsync(receiptId, draftId, expected, ct);
        var line = await db.ReceiptLineVersions.SingleOrDefaultAsync(row => row.ReceiptId == receiptId && row.DraftId == draftId &&
            row.LineIdentityId == lineIdentityId, ct) ?? throw new CatalogApiException(404, "unknown_receipt_line");
        CatalogProposal? proposal = null;
        if (proposalId is { } id)
        {
            proposal = await db.CatalogProposals.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct)
                ?? throw new CatalogApiException(422, "unknown_proposal");
            if (proposal.TargetType != ProposalTargetType.CommercialProduct ||
                proposal.Status is not (ProposalStatus.Draft or ProposalStatus.Submitted or ProposalStatus.Approved))
                throw new CatalogApiException(422, "proposal_not_linkable");
        }

        var now = clock.GetUtcNow();
        RelinkTarget? approved = null;
        if (proposal is { Status: ProposalStatus.Approved } &&
            (await CatalogLinking.TargetsAsync(db, writer.Workspace, proposal.BundleId, ct)).SingleOrDefault(row => row.ProposalId == proposal.Id) is
            { ProductVerified: true } verified) approved = verified;

        void Link(ReceiptLineVersion row, string reason)
        {
            row.ProposalId = proposalId;
            if (approved is not null && (row.ProductId is null || row.ProductId == approved.ProductId))
                CatalogLinking.Apply(row, approved, CatalogLinking.FormatFor(approved, draft.PurchaseDate, AliasNormalizer.Normalize(CatalogLinking.LineText(row))));
            db.CatalogLinkEvents.Add(new CatalogLinkEvent
            {
                Id = Guid.NewGuid(), WorkspaceId = writer.Workspace, ReceiptId = receiptId, SnapshotId = draftId, IsPublished = false,
                LineIdentityId = row.LineIdentityId, ProposalId = proposalId, BundleId = proposal?.BundleId,
                Action = proposalId is null ? CatalogLinkAction.Unlinked : CatalogLinkAction.Linked, ProductId = row.ProductId, FormatId = row.FormatId,
                Reason = reason, ActorId = actor.UserId, CreatedAt = now
            });
        }

        Link(line, proposalId is null ? "manual-unlink" : how == "from-line" ? "proposal-from-line" : "manual-link");
        // The same printed article on other rows of the draft (same cleaned text, code and kind) without product or proposal of its
        // own stands for the same proposal: one proposal, never a duplicate. Amounts and quantities are never touched.
        var equivalent = new List<Guid>();
        if (includeEquivalent && proposalId is not null && ReceiptLineText.OccurrenceKey(line) is { } key)
        {
            var others = await db.ReceiptLineVersions.Where(row => row.ReceiptId == receiptId && row.DraftId == draftId &&
                row.LineIdentityId != lineIdentityId && row.ProductId == null && row.ProposalId == null).ToListAsync(ct);
            foreach (var other in others.OrderBy(row => row.Sequence).Where(row => ReceiptLineText.OccurrenceKey(row) == key))
            {
                Link(other, "proposal-from-line-equivalent");
                equivalent.Add(other.LineIdentityId);
            }
        }
        draft.Version++;
        draft.UpdatedAt = now;
        return new LineLinkView(receiptId, draftId, draft.Version, lineIdentityId, line.ProposalId, line.ProductId, line.FormatId,
            equivalent.Count == 0 ? null : equivalent.ToArray());
    }

    private async Task<(Receipt Receipt, ReceiptDraft Draft)> LockDraftAsync(Guid receiptId, Guid draftId, long expected, CancellationToken ct)
    {
        var workspace = writer.Workspace;
        var receipt = await db.Receipts.FromSqlInterpolated($"""
            SELECT * FROM personal.receipts WHERE workspace_id = {workspace} AND id = {receiptId} FOR UPDATE
            """).SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(404, "not_found");
        var draft = await db.ReceiptDrafts.FromSqlInterpolated($"""
            SELECT * FROM personal.receipt_drafts WHERE workspace_id = {workspace} AND receipt_id = {receiptId} AND id = {draftId} FOR UPDATE
            """).SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(404, "not_found");
        if (draft.Version != expected) throw new CatalogApiException(412, "draft_version_mismatch");
        if (receipt.Status == ReceiptStatus.Voided || receipt.WorkingDraftId != draft.Id || !CatalogLinking.OpenDraft.Contains(draft.Status))
            throw new CatalogApiException(409, "draft_not_editable");
        return (receipt, draft);
    }

    // ---- Published revisions: preview and explicit bulk relink ---------------------------------------------------

    public async Task<RelinkPreviewView> PreviewAsync(Guid bundleId, CancellationToken ct)
    {
        var (targets, candidates) = await ComputeAsync(bundleId, null, ct);
        return new RelinkPreviewView(bundleId, targets.Select(row => new RelinkTargetView(row.ProposalId, row.Key, row.ProductId, row.FormatId)).ToArray(),
            candidates.Select(row => row.View).OrderBy(row => row.PurchaseDate).ThenBy(row => row.ReceiptId).ThenBy(row => row.Sequence).ToArray());
    }

    public Task<RelinkResultView> RelinkAsync(Guid bundleId, RelinkInput input, CancellationToken ct)
    {
        var selections = input.Selections ?? [];
        if (selections.Length is 0 or > MaxSelections || selections.Any(row => row.ReceiptId is null || row.LineIdentityId is null ||
                row.ExpectedRevisionId is null || row.ReceiptId == Guid.Empty || row.LineIdentityId == Guid.Empty || row.ExpectedRevisionId == Guid.Empty) ||
            selections.GroupBy(row => (row.ReceiptId, row.LineIdentityId)).Any(group => group.Count() > 1))
            throw new CatalogApiException(422, "invalid_relink_selection");
        var byReceipt = selections.GroupBy(row => row.ReceiptId!.Value).OrderBy(group => group.Key).ToArray();
        return writer.RunAsync(async () =>
        {
            await prices.LockReceiptPublicationAsync(writer.Workspace, ct);
            var results = new List<RelinkReceiptResult>();
            foreach (var group in byReceipt)
                results.Add(await RelinkReceiptAsync(bundleId, group.Key, group.ToArray(), ct));
            return new RelinkResultView(bundleId, results.ToArray());
        }, ct);
    }

    private async Task<RelinkReceiptResult> RelinkReceiptAsync(Guid bundleId, Guid receiptId, RelinkSelectionInput[] selections, CancellationToken ct)
    {
        var workspace = writer.Workspace;
        var receipt = await db.Receipts.FromSqlInterpolated($"""
            SELECT * FROM personal.receipts WHERE workspace_id = {workspace} AND id = {receiptId} FOR UPDATE
            """).SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(404, "not_found");
        if (receipt.Status == ReceiptStatus.Voided) throw new CatalogApiException(409, "receipt_voided");
        var current = receipt.PublishedRevisionId ?? throw new CatalogApiException(409, "published_revision_required");
        var lineIds = selections.Select(row => row.LineIdentityId!.Value).ToArray();
        var expectedRevisions = selections.Select(row => row.ExpectedRevisionId!.Value).Distinct().ToArray();
        if (expectedRevisions.Length != 1) throw new CatalogApiException(422, "invalid_relink_selection");

        if (expectedRevisions[0] != current)
        {
            // A re-run after the relink committed is a no-op: the current revision is the one this bundle's relink created.
            var done = await db.CatalogLinkEvents.AsNoTracking().Where(row => row.ReceiptId == receiptId && row.BundleId == bundleId &&
                row.SnapshotId == current && row.IsPublished && row.Action == CatalogLinkAction.Relinked && lineIds.Contains(row.LineIdentityId))
                .Select(row => row.LineIdentityId).Distinct().CountAsync(ct);
            var currentNumber = await db.ReceiptRevisions.AsNoTracking().Where(row => row.Id == current).Select(row => row.RevisionNumber).SingleAsync(ct);
            if (done == lineIds.Length) return new RelinkReceiptResult(receiptId, current, currentNumber, [], true);
            throw new CatalogApiException(412, "stale_revision");
        }
        if (receipt.WorkingDraftId is not null) throw new CatalogApiException(409, "working_draft_open");

        var (_, candidates) = await ComputeAsync(bundleId, receiptId, ct);
        var chosen = new List<Candidate>();
        foreach (var lineId in lineIds)
        {
            var candidate = candidates.SingleOrDefault(row => row.View.LineIdentityId == lineId && row.View.State != "Pending")
                ?? throw new CatalogApiException(422, "line_not_relinkable");
            chosen.Add(candidate);
        }
        var work = chosen.Where(row => row.View.Selectable).ToArray();
        if (work.Length == 0) return new RelinkReceiptResult(receiptId, current, chosen[0].View.RevisionNumber, [], true);

        var now = clock.GetUtcNow();
        var prior = await db.ReceiptRevisions.AsNoTracking().SingleAsync(row => row.Id == current && row.ReceiptId == receiptId, ct);
        var snapshot = await ReceiptSnapshot.ReadAsync(db, receiptId, prior.Id, published: true, ct);
        var revision = new ReceiptRevision
        {
            Id = Guid.NewGuid(), WorkspaceId = workspace, ReceiptId = receiptId, PreviousRevisionId = prior.Id,
            PublishedFromDraftId = prior.PublishedFromDraftId, RevisionNumber = prior.RevisionNumber + 1, PublishedByUserId = actor.UserId,
            PublishedAt = now, Reason = RelinkReason, ReconciliationStatus = prior.ReconciliationStatus, StoreId = prior.StoreId,
            MerchantName = prior.MerchantName, MerchantAddress = prior.MerchantAddress, MerchantVatNumber = prior.MerchantVatNumber,
            ReceiptNumber = prior.ReceiptNumber, PurchaseDate = prior.PurchaseDate, PurchaseTime = prior.PurchaseTime, TimeZone = prior.TimeZone,
            Currency = prior.Currency, DeclaredTotal = prior.DeclaredTotal, ComputedDue = prior.ComputedDue, FiscalFingerprint = prior.FiscalFingerprint
        };
        db.ReceiptRevisions.Add(revision);
        await db.SaveChangesAsync(ct);
        // Same content, same line identities; only the selected lines change (non-economic revision, amounts are copied as they are).
        var copied = snapshot.CopyTo(db, revision.Id, published: true, evaluated: null);
        foreach (var item in work)
        {
            var line = copied.Single(row => row.LineIdentityId == item.View.LineIdentityId);
            CatalogLinking.Apply(line, item.Target, item.View.TargetFormatId);
            db.CatalogLinkEvents.Add(new CatalogLinkEvent
            {
                Id = Guid.NewGuid(), WorkspaceId = workspace, ReceiptId = receiptId, SnapshotId = revision.Id, IsPublished = true,
                LineIdentityId = line.LineIdentityId, ProposalId = item.Target.ProposalId, BundleId = bundleId, Action = CatalogLinkAction.Relinked,
                ProductId = line.ProductId, FormatId = line.FormatId, Reason = RelinkReason, ActorId = actor.UserId, CreatedAt = now
            });
        }
        await db.SaveChangesAsync(ct);
        await prices.RevisionPublishedAsync(revision, copied, now, ct);
        receipt.PublishedRevisionId = revision.Id;
        receipt.Version++;
        db.ReceiptLifecycleAudits.Add(new ReceiptLifecycleAudit
        {
            Id = Guid.NewGuid(), WorkspaceId = workspace, ReceiptId = receiptId, ActorId = actor.UserId, RevisionId = revision.Id,
            ReceiptVersion = receipt.Version, Action = ReceiptLifecycleAction.Relinked, Reason = RelinkReason, CreatedAt = now
        });
        return new RelinkReceiptResult(receiptId, revision.Id, revision.RevisionNumber, work.Select(row => row.View.LineIdentityId).ToArray(), false);
    }

    // ---- Candidate computation (shared by preview and relink) ------------------------------------------------------

    private sealed record Candidate(RelinkLineView View, RelinkTarget Target);

    private async Task<(RelinkTarget[] Targets, List<Candidate> Candidates)> ComputeAsync(Guid bundleId, Guid? onlyReceipt, CancellationToken ct)
    {
        var bundle = await db.CatalogProposalBundles.AsNoTracking().SingleOrDefaultAsync(row => row.Id == bundleId, ct)
            ?? throw new CatalogApiException(404, "not_found");
        if (bundle.Status != ProposalStatus.Approved) throw new CatalogApiException(409, "bundle_not_approved");
        var targets = await CatalogLinking.TargetsAsync(db, bundle.WorkspaceId, bundleId, ct);
        var candidates = new List<Candidate>();
        if (targets.Length == 0) return (targets, candidates);

        var receipts = await db.Receipts.AsNoTracking().Where(row => row.Status == ReceiptStatus.Active && row.PublishedRevisionId != null &&
            (onlyReceipt == null || row.Id == onlyReceipt)).ToArrayAsync(ct);
        var revisionIds = receipts.Select(row => row.PublishedRevisionId!.Value).ToArray();
        var revisions = await db.ReceiptRevisions.AsNoTracking().Where(row => revisionIds.Contains(row.Id)).ToDictionaryAsync(row => row.ReceiptId, ct);
        var storeIds = revisions.Values.Where(row => row.StoreId != null).Select(row => row.StoreId!.Value).Distinct().ToArray();
        var chains = await db.Stores.AsNoTracking().Where(row => storeIds.Contains(row.Id) && row.IsVerified).ToDictionaryAsync(row => row.Id, row => row.ChainId, ct);
        var lines = await db.ReceiptLineVersions.AsNoTracking().Where(row => row.IsPublished && revisionIds.Contains(row.SnapshotId) &&
            row.Kind == ReceiptLineKind.Product).OrderBy(row => row.Sequence).ToArrayAsync(ct);

        foreach (var line in lines)
        {
            var receipt = receipts.Single(row => row.PublishedRevisionId == line.SnapshotId);
            var revision = revisions[receipt.Id];
            Guid? chain = revision.StoreId is { } store && chains.TryGetValue(store, out var found) ? found : null;
            // Aliases written before line-text-v2 used the legacy text: both are looked up, the cleaned one first.
            var texts = ReceiptLineText.AliasTexts(line).Select(AliasNormalizer.Normalize).Where(text => text.Length > 0).Distinct().ToArray();
            var normalized = texts.FirstOrDefault() ?? "";
            var code = line.PrintedCode?.Trim().ToUpperInvariant();
            var matches = new List<(RelinkTarget Target, string Match, string? Pending)>();
            foreach (var target in targets)
            {
                if (line.ProposalId == target.ProposalId) matches.Add((target, "Linked", null));
                else if (texts.Length > 0 && target.Aliases.Any(alias => texts.Contains(alias.NormalizedText)))
                {
                    var exact = chain is { } chainId && target.Aliases.Any(alias => alias.ChainId == chainId && texts.Contains(alias.NormalizedText) &&
                        (alias.StoreId == null || alias.StoreId == revision.StoreId) && (alias.PrintedCode == null || alias.PrintedCode == code) &&
                        alias.ValidFrom <= revision.PurchaseDate && (alias.ValidTo == null || revision.PurchaseDate < alias.ValidTo));
                    matches.Add((target, "AliasMatch", exact ? null : chain is null ? "ChainUnknown" : "AliasScopeMismatch"));
                }
            }

            var ambiguous = matches.Select(row => row.Target.ProductId).Distinct().Count() > 1;
            foreach (var (target, match, pending) in matches)
            {
                var format = CatalogLinking.FormatFor(target, revision.PurchaseDate, normalized);
                var reason = pending ?? (ambiguous ? "AmbiguousTarget" : !target.ProductVerified ? "CanonicalNotVerified"
                    : receipt.WorkingDraftId is not null ? "WorkingDraftOpen"
                    : line.ProductId is { } existing && existing != target.ProductId ? "AlreadyResolvedDifferently" : null);
                var already = reason is null && line.ProductId == target.ProductId && (format is null || line.FormatId == format);
                var state = reason is not null ? "Pending" : already ? "AlreadyLinked" : "Ready";
                var shownFormat = format ?? (line.ProductId == target.ProductId ? line.FormatId : null);
                candidates.Add(new Candidate(new RelinkLineView(receipt.Id, revision.Id, revision.RevisionNumber, revision.PurchaseDate,
                    line.LineIdentityId, line.Sequence, CatalogLinking.LineText(line), line.ProductId, line.FormatId, target.ProductId, shownFormat,
                    match, state, reason, state == "Ready"), target));
            }
        }
        return (targets, candidates);
    }
}

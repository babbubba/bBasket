using System.Data;
using bBasket.Api.Market;
using bBasket.Api.Security;
using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Imaging;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using bBasket.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace bBasket.Api.Receipts;

internal sealed class ReceiptWorkflow(
    BasketDbContext db, RequestActor actor, ReceiptIdempotency idempotency,
    ReceiptUploadService uploads, IServiceProvider services, TimeProvider clock, IOptionsMonitor<PricePublicationOptions> publication)
{
    private Guid Workspace => actor.WorkspaceId!.Value;

    internal Task<ReceiptOperationResult<ReceiptMutationResponse>> CreateManualAsync(ReceiptDraftInput input, string key, CancellationToken ct)
    {
        var normalized = ReceiptInput.Normalize(input);
        return idempotency.RunAsync("manual", key, ReceiptInput.Hash(normalized), async token =>
        {
            var (receipt, draft) = await NewDraftAsync(token);
            await ApplyAsync(draft, normalized, token);
            await db.SaveChangesAsync(token);
            return await ResultAsync(receipt, draft, null, token);
        }, ct);
    }

    internal async Task<ReceiptOperationResult<ReceiptMutationResponse>> CompleteUploadAsync(Guid uploadId,
        CompleteReceiptUploadInput input, long expectedVersion, string key, CancellationToken ct)
    {
        if (input.Mode is not ("Manual" or "Ai")) throw new ReceiptApiException(422, "invalid_receipt_mode");
        var ai = input.Mode == "Ai";
        if (ai && input.Receipt is not null) throw new ReceiptApiException(422, "ai_upload_does_not_accept_edits");
        var payload = input with
        {
            PageHashes = ReceiptInput.NormalizeHashes(input.PageHashes),
            Receipt = input.Receipt is not null ? ReceiptInput.Normalize(input.Receipt) : null
        };
        var result = await idempotency.RunAsync("complete-upload", key, ReceiptInput.Hash(new
        {
            uploadId, expectedVersion, payload
        }), async token =>
        {
            var stage = await uploads.LockOpenUploadAsync(Workspace, actor.UserId, uploadId, token);
            var replacing = stage.DraftId.HasValue;
            Receipt receipt;
            ReceiptDraft draft;
            if (replacing)
            {
                receipt = await LockReceiptAsync(stage.ReceiptId!.Value, token);
                draft = await LockDraftAsync(receipt.Id, stage.DraftId!.Value, token);
                EnsureVersion(draft.Version, stage.ExpectedDraftVersion!.Value);
                EnsureEditable(receipt, draft);
            }
            else
            {
                (receipt, draft) = await NewDraftAsync(token);
            }

            await uploads.AttachAsync(stage, draft, expectedVersion, payload.PageHashes!, token);
            if (payload.Receipt is { } manual) await ApplyAsync(draft, manual, token);
            if (replacing) Touch(draft);
            draft.Status = ai ? ReceiptDraftStatus.Processing : ReceiptDraftStatus.Draft;
            Guid? jobId = null;
            if (ai)
            {
                var queue = services.GetService<ReceiptProcessingQueue>()
                    ?? throw new ReceiptApiException(503, "processing_unavailable");
                jobId = await queue.AddAsync(draft, actor.UserId, token);
            }
            await db.SaveChangesAsync(token);
            return await ResultAsync(receipt, draft, jobId, token);
        }, ct);

        if (result.Body.JobId is { } job && services.GetService<ReceiptProcessingQueue>() is { } dispatcher)
        {
            await dispatcher.DispatchAfterCommitAsync(job, ct);
        }
        return result;
    }

    /// <summary>
    /// Recomputes the routing of the draft's lines (alias lookup, ProductResolver, MerchandiseClassifier) as a resolution-only job:
    /// no transcription, no extraction. The job is bound to the new draft version (any later edit fences it out), the draft stays
    /// editable, and the result lands in the Resolution of the draft's current extraction. 202 with the job id.
    /// </summary>
    internal async Task<ReceiptOperationResult<ReceiptMutationResponse>> RecomputeResolutionAsync(Guid receiptId, Guid draftId,
        ReceiptRecomputeInput? input, long expectedVersion, string key, CancellationToken ct)
    {
        var ids = input?.LineIdentityIds?.Distinct().Order().ToArray() ?? [];
        if (ids.Length > 500 || ids.Any(id => id == Guid.Empty)) throw new ReceiptApiException(422, "invalid_receipt_line");
        var queue = services.GetService<ReceiptProcessingQueue>() ?? throw new ReceiptApiException(503, "processing_unavailable");
        var result = await idempotency.RunAsync("resolution-recompute", key,
            ReceiptInput.Hash(new { receiptId, draftId, expectedVersion, ids }), async token =>
        {
            var receipt = await LockReceiptAsync(receiptId, token);
            var draft = await LockDraftAsync(receiptId, draftId, token);
            EnsureVersion(draft.Version, expectedVersion);
            EnsureEditable(receipt, draft);
            if (!await db.ReceiptDraftExtractions.AnyAsync(row => row.ReceiptId == receiptId && row.DraftId == draftId, token))
                throw new ReceiptApiException(409, "extraction_required");
            if (await db.ProcessingJobs.AnyAsync(row => row.ReceiptId == receiptId && row.DraftId == draftId &&
                    (row.Status == ProcessingJobStatus.Queued || row.Status == ProcessingJobStatus.Running ||
                     row.Status == ProcessingJobStatus.RetryScheduled), token))
                throw new ReceiptApiException(409, "recompute_in_progress");
            if (ids.Length > 0 && await db.ReceiptLineVersions.CountAsync(row => row.DraftId == draftId && ids.Contains(row.LineIdentityId), token) != ids.Length)
                throw new ReceiptApiException(422, "unknown_receipt_line");
            // Each request gets its own draft version: the job is fenced to it and a request never collides with another job.
            Touch(draft);
            var jobId = await queue.AddResolutionAsync(draft, actor.UserId, ids, token);
            await db.SaveChangesAsync(token);
            return await ResultAsync(receipt, draft, jobId, token);
        }, ct);
        if (result.Body.JobId is { } job) await queue.DispatchAfterCommitAsync(job, ct);
        return result;
    }

    internal async Task<ReceiptDraftView> EditAsync(Guid receiptId, Guid draftId, ReceiptDraftInput input,
        long expectedVersion, CancellationToken ct)
    {
        var normalized = ReceiptInput.Normalize(input);
        if (normalized is { Header: null, Lines: null }) throw new ReceiptApiException(422, "empty_receipt_edit");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ReceiptIdempotency.RequireActiveActorAsync(db, actor, ct);
        var receipt = await LockReceiptAsync(receiptId, ct);
        var draft = await LockDraftAsync(receiptId, draftId, ct);
        EnsureVersion(draft.Version, expectedVersion);
        EnsureEditable(receipt, draft);
        await ApplyAsync(draft, normalized, ct);
        if (draft.Status == ReceiptDraftStatus.Failed) draft.Status = ReceiptDraftStatus.NeedsReview;
        Touch(draft);
        await db.SaveChangesAsync(ct);
        var view = await ViewAsync(draft, ct);
        await transaction.CommitAsync(ct);
        return view;
    }

    internal async Task<ReceiptDraftView> ReadAsync(Guid receiptId, Guid draftId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var draft = await db.ReceiptDrafts.AsNoTracking().SingleOrDefaultAsync(row =>
            row.ReceiptId == receiptId && row.Id == draftId, ct) ?? throw new ReceiptApiException(404, "not_found");
        var view = await ViewAsync(draft, ct);
        await transaction.CommitAsync(ct);
        return view;
    }

    internal async Task<ReceiptJobView> ReadJobAsync(Guid jobId, CancellationToken ct)
    {
        var job = await db.ProcessingJobs.AsNoTracking().SingleOrDefaultAsync(row => row.Id == jobId, ct)
            ?? throw new ReceiptApiException(404, "not_found");
        var extraction = await ReceiptExtractionStatus.ForJobAsync(db, job, ct);
        return new ReceiptJobView(job.Id, job.ReceiptId, job.DraftId, job.Status.ToString(), job.Attempt,
            job.NextAttemptAt, job.LastError?.ToString(), extraction?.Outcome, extraction?.Failure);
    }

    internal Task<ReceiptOperationResult<ReceiptMutationResponse>> DecideAsync(Guid receiptId, Guid draftId,
        DuplicateDecisionInput input, long expectedVersion, string key, CancellationToken ct)
    {
        var decision = ReceiptInput.ParseEnum<ReceiptDuplicateResolution>(input.Decision);
        var reason = ReceiptInput.Text(input.Reason, 400) ?? throw new ReceiptApiException(422, "duplicate_reason_required");
        var otherId = input.CandidateReceiptId;
        if (otherId == Guid.Empty || otherId == receiptId ||
            (decision == ReceiptDuplicateResolution.MergePages && input.ExpectedCandidateDraftVersion is not > 0))
        {
            throw new ReceiptApiException(422, "invalid_duplicate_decision");
        }

        var hash = ReceiptInput.Hash(new { receiptId, draftId, expectedVersion, decision, reason, otherId, input.ExpectedCandidateDraftVersion });
        return idempotency.RunAsync("duplicate-decision", key, hash, async token =>
        {
            // Collision decisions always lock both receipt roots in the same order.
            var firstId = receiptId.CompareTo(otherId) < 0 ? receiptId : otherId;
            var first = await LockReceiptAsync(firstId, token);
            var second = await LockReceiptAsync(firstId == receiptId ? otherId : receiptId, token);
            var receipt = first.Id == receiptId ? first : second;
            var candidate = first.Id == otherId ? first : second;
            var draft = await LockDraftAsync(receiptId, draftId, token);
            EnsureVersion(draft.Version, expectedVersion);
            EnsureEditable(receipt, draft);
            if (draft.FiscalFingerprint is not { } print ||
                !await Candidates(receipt.Id, print).AnyAsync(row => row.Id == otherId, token))
            {
                throw new ReceiptApiException(409, "not_a_duplicate_candidate");
            }

            var merged = 0;
            if (decision != ReceiptDuplicateResolution.KeepBoth)
            {
                if (receipt.Status != ReceiptStatus.Unpublished || receipt.PublishedRevisionId.HasValue)
                    throw new ReceiptApiException(409, "published_receipt_preserved");
                if (decision == ReceiptDuplicateResolution.MergePages)
                {
                    if (candidate.WorkingDraftId is not { } working)
                        throw new ReceiptApiException(409, "candidate_draft_required");
                    var target = await LockDraftAsync(otherId, working, token);
                    EnsureVersion(target.Version, input.ExpectedCandidateDraftVersion!.Value);
                    EnsureEditable(candidate, target);
                    if (target.FiscalFingerprint != print) throw new ReceiptApiException(409, "candidate_draft_mismatch");
                    merged = await uploads.MergePagesAsync(draft, target, token);
                    if (merged > 0) Touch(target);
                }
                draft.Status = ReceiptDraftStatus.Cancelled;
                receipt.WorkingDraftId = null;
                receipt.Version++;
            }

            db.ReceiptDuplicateAudits.Add(new ReceiptDuplicateAudit
            {
                Id = Guid.NewGuid(), WorkspaceId = Workspace, ReceiptId = receipt.Id, DraftId = draft.Id,
                DraftVersion = draft.Version, CandidateReceiptId = candidate.Id, ActorId = actor.UserId,
                Fingerprint = print, Reason = reason, Resolution = decision, PagesMerged = merged, CreatedAt = clock.GetUtcNow()
            });
            Touch(draft);
            await db.SaveChangesAsync(token);
            return await ResultAsync(receipt, draft, null, token, StatusCodes.Status200OK);
        }, ct);
    }

    private async Task<(Receipt Receipt, ReceiptDraft Draft)> NewDraftAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var receipt = new Receipt { Id = Guid.NewGuid(), WorkspaceId = Workspace, CreatedAt = now };
        db.Receipts.Add(receipt);
        await db.SaveChangesAsync(ct);
        var draft = new ReceiptDraft
        {
            Id = Guid.NewGuid(), WorkspaceId = Workspace, ReceiptId = receipt.Id, CreatedAt = now, UpdatedAt = now
        };
        db.ReceiptDrafts.Add(draft);
        await db.SaveChangesAsync(ct);
        receipt.WorkingDraftId = draft.Id;
        return (receipt, draft);
    }

    private async Task ApplyAsync(ReceiptDraft draft, ReceiptDraftInput input, CancellationToken ct)
    {
        if (input.Header is { } header)
        {
            if (header.StoreId is { } store && store != draft.StoreId)
            {
                // A new store must be usable now: store and chain Verified.
                var chain = await db.VerifiedStores().Where(row => row.Id == store).Select(row => (Guid?)row.ChainId)
                    .SingleOrDefaultAsync(ct) ?? throw new ReceiptApiException(422, "invalid_receipt_store");
                // The same rule as the store relink of a published receipt: never a store of another known chain.
                if (await bBasket.Api.Catalog.StoreChainRule.MismatchAsync(db, chain, draft.StoreId, header.MerchantName, ct))
                    throw new ReceiptApiException(422, bBasket.Api.Catalog.StoreChainRule.MismatchCode);
            }
            else if (header.StoreId is { } kept && RetailerNormalizer.NameKey(header.MerchantName) != RetailerNormalizer.NameKey(draft.MerchantName))
            {
                // The store stays but the printed merchant name changes: the new name may belong to another known chain (R8-I2), which
                // would attach the kept store to the wrong chain. The kept store is checked with the chain it has, whatever its status.
                var chain = await db.Stores.AsNoTracking().Where(row => row.Id == kept).Select(row => (Guid?)row.ChainId).SingleOrDefaultAsync(ct);
                if (chain is { } storeChain && await bBasket.Api.Catalog.StoreChainRule.MismatchAsync(db, storeChain, kept, header.MerchantName, ct))
                    throw new ReceiptApiException(422, bBasket.Api.Catalog.StoreChainRule.MismatchCode);
            }

            draft.StoreId = header.StoreId;
            draft.MerchantName = header.MerchantName;
            draft.MerchantAddress = header.MerchantAddress;
            draft.MerchantVatNumber = header.MerchantVatNumber;
            draft.ReceiptNumber = header.ReceiptNumber;
            draft.PurchaseDate = header.PurchaseDate;
            draft.PurchaseTime = header.PurchaseTime;
            draft.TimeZone = header.TimeZone;
            draft.Currency = header.Currency;
            draft.DeclaredTotal = ReceiptInput.ReadDecimal(header.DeclaredTotal);
            draft.FiscalFingerprint = ReceiptFingerprint.For(draft);
        }
        if (input.Lines is { } lines)
        {
            await ReceiptDraftLines.ReplaceAsync(db, draft, lines, clock.GetUtcNow(), ct);
        }
    }

    private async Task<ReceiptDraftView> ViewAsync(ReceiptDraft draft, CancellationToken ct)
    {
        var header = new ReceiptHeaderInput(draft.StoreId, draft.MerchantName, draft.MerchantAddress,
            draft.MerchantVatNumber, draft.ReceiptNumber, draft.PurchaseDate, draft.PurchaseTime, draft.TimeZone,
            draft.Currency, ReceiptInput.Format(draft.DeclaredTotal, 2));
        var lines = await db.ReceiptLineVersions.AsNoTracking().Where(row => row.DraftId == draft.Id)
            .OrderBy(row => row.Sequence).ToArrayAsync(ct);
        var images = await db.ReceiptImages.AsNoTracking().Where(row => row.DraftId == draft.Id)
            .OrderBy(row => row.PageIndex).Select(row => new { row.Id, row.PageIndex, row.Data.MimeType, row.Data.Bytes, row.Data.DerivedSha256 })
            .ToArrayAsync(ct);
        var imageViews = await ReceiptNormalizedImages.AttachAsync(db, services.GetService<ReceiptNormalizationOptions>(),
            images.Select(row => (new ReceiptImageView(row.Id, row.PageIndex, row.MimeType, row.Bytes, $"/api/v1/receipt-images/{row.Id}"),
                row.DerivedSha256)).ToArray(), ct);
        var payments = await db.ReceiptPayments.AsNoTracking().Where(row => row.DraftId == draft.Id)
            .OrderBy(row => row.Kind).ThenByDescending(row => row.AppliedAmount).ThenBy(row => row.Id).ToArrayAsync(ct);
        var lineContext = await ReceiptDraftLines.LoadContextAsync(db, draft.Id, lines, publication.CurrentValue.TrustExtractedAmounts, ct);
        var extraction = await ReceiptExtractionStatus.ForDraftAsync(db, draft.Id, ct);
        return new ReceiptDraftView(draft.ReceiptId, draft.Id, draft.Version, draft.Status.ToString(), header,
            lines.Select(row => ReceiptDraftLines.View(row, lineContext)).ToArray(),
            imageViews, await DuplicateAsync(draft, ct),
            draft.BasePublishedRevisionId, draft.PreviousWorkingDraftId,
            payments.Select(row => new ReceiptPaymentView(row.Kind.ToString(), ReceiptInput.Format(row.AppliedAmount, 2)!,
                ReceiptInput.Format(row.Tendered, 2), ReceiptInput.Format(row.Change, 2))).ToArray(),
            extraction?.JobId, extraction?.Outcome, extraction?.ErrorCode, extraction?.Failure);
    }

    private async Task<ReceiptOperationResult<ReceiptMutationResponse>> ResultAsync(Receipt receipt, ReceiptDraft draft,
        Guid? jobId, CancellationToken ct, int? status = null)
    {
        var location = jobId.HasValue
            ? $"/api/v1/jobs/{jobId}" : $"/api/v1/receipts/{receipt.Id}/drafts/{draft.Id}";
        return new ReceiptOperationResult<ReceiptMutationResponse>(status ?? (jobId.HasValue ? 202 : 201), location,
            draft.Version, new ReceiptMutationResponse(receipt.Id, draft.Id, draft.Version, jobId, await DuplicateAsync(draft, ct)));
    }

    internal async Task<ReceiptDuplicateView?> DuplicateAsync(ReceiptDraft draft, CancellationToken ct)
    {
        if (draft.FiscalFingerprint is not { } print) return null;
        var existing = await Candidates(draft.ReceiptId, print).OrderBy(row => row.CreatedAt).ThenBy(row => row.Id)
            .Take(10).Select(row => row.Id).ToArrayAsync(ct);
        var decision = await db.ReceiptDuplicateAudits.AsNoTracking().Where(row => row.DraftId == draft.Id && row.Fingerprint == print)
            .OrderByDescending(row => row.DraftVersion).FirstOrDefaultAsync(ct);
        return existing.Length == 0 && decision is null ? null : new ReceiptDuplicateView(
            existing.Length > 0 && decision is null && draft.Status != ReceiptDraftStatus.Cancelled, existing,
            decision?.Resolution.ToString(), decision?.CandidateReceiptId);
    }

    private IQueryable<Receipt> Candidates(Guid receiptId, string fingerprint) => DuplicateCandidates(db, receiptId, fingerprint);

    /// <summary>
    /// The duplicate rule, shared with every flow that changes a fingerprint (store relink preview): another non-voided receipt of the
    /// workspace whose working draft or published revision has the same fiscal fingerprint.
    /// </summary>
    internal static IQueryable<Receipt> DuplicateCandidates(BasketDbContext db, Guid receiptId, string fingerprint)
        => db.Receipts.AsNoTracking().Where(row => row.Id != receiptId && row.Status != ReceiptStatus.Voided &&
            (db.ReceiptDrafts.Any(draft => draft.Id == row.WorkingDraftId && draft.FiscalFingerprint == fingerprint) ||
             db.ReceiptRevisions.Any(revision => revision.Id == row.PublishedRevisionId && revision.FiscalFingerprint == fingerprint)));

    internal async Task<Receipt> LockReceiptAsync(Guid receiptId, CancellationToken ct)
        => await db.Receipts.FromSqlInterpolated($"""
            SELECT * FROM personal.receipts WHERE workspace_id = {Workspace} AND id = {receiptId} FOR UPDATE
            """).SingleOrDefaultAsync(ct) ?? throw new ReceiptApiException(404, "not_found");

    internal async Task<ReceiptDraft> LockDraftAsync(Guid receiptId, Guid draftId, CancellationToken ct)
        => await db.ReceiptDrafts.FromSqlInterpolated($"""
            SELECT * FROM personal.receipt_drafts
            WHERE workspace_id = {Workspace} AND receipt_id = {receiptId} AND id = {draftId} FOR UPDATE
            """).SingleOrDefaultAsync(ct) ?? throw new ReceiptApiException(404, "not_found");

    internal static void EnsureVersion(long actual, long expected)
    {
        if (actual != expected) throw new ReceiptApiException(412, "draft_version_mismatch");
    }

    internal static void EnsureEditable(Receipt receipt, ReceiptDraft draft)
    {
        if (receipt.Status == ReceiptStatus.Voided || receipt.WorkingDraftId != draft.Id ||
            draft.Status is not (ReceiptDraftStatus.Draft or ReceiptDraftStatus.NeedsReview or ReceiptDraftStatus.Failed))
        {
            throw new ReceiptApiException(409, "draft_not_editable");
        }
    }

    private void Touch(ReceiptDraft draft)
    {
        draft.Version++;
        draft.UpdatedAt = clock.GetUtcNow();
    }
}

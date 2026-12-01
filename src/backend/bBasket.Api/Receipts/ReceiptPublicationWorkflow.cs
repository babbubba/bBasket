using System.Data;
using bBasket.Api.Security;
using bBasket.Domain.Receipts;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

internal sealed class ReceiptPublicationWorkflow(BasketDbContext db, RequestActor actor, ReceiptWorkflow intake,
    ReceiptIdempotency idempotency, IServiceProvider services, TimeProvider clock)
{
    private Guid Workspace => actor.WorkspaceId!.Value;

    internal async Task<ReceiptReviewResponse> ReviewAsync(Guid receiptId, Guid draftId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var receipt = await ReadReceiptAsync(receiptId, ct);
        var draft = await db.ReceiptDrafts.AsNoTracking().SingleOrDefaultAsync(row => row.ReceiptId == receiptId && row.Id == draftId, ct)
            ?? throw new ReceiptApiException(404, "not_found");
        var (_, _, review) = await ReviewDraftAsync(receipt, draft, null, ct);
        await transaction.CommitAsync(ct);
        return review;
    }

    internal async Task<ReceiptOperationResult<ReceiptConfirmedResponse>> ConfirmAsync(Guid receiptId, Guid draftId,
        ReceiptConfirmationInput input, long expected, string key, CancellationToken ct)
    {
        var mode = input.Mode ?? "Normal";
        if (mode is not ("Normal" or "Discrepancy") || input.BasePublishedRevisionId == Guid.Empty)
            throw new ReceiptApiException(422, "invalid_confirmation");
        var reason = ReceiptInput.Text(input.Reason, 400);
        var attestation = ReceiptInput.Text(input.CoverageAttestation, 400);
        var lineage = NormalizeLineage(input.Lineage);
        var payload = ReceiptInput.Hash(new { receiptId, draftId, expected, mode, input.BasePublishedRevisionId, reason, attestation, lineage });
        Guid[] fenced = [];
        var response = await idempotency.RunAsync("confirm", key, payload, async token =>
        {
            var receipt = await intake.LockReceiptAsync(receiptId, token);
            var draft = await intake.LockDraftAsync(receiptId, draftId, token);
            ReceiptWorkflow.EnsureVersion(draft.Version, expected);
            ReceiptWorkflow.EnsureEditable(receipt, draft);
            if (draft.BasePublishedRevisionId != receipt.PublishedRevisionId ||
                input.BasePublishedRevisionId != draft.BasePublishedRevisionId)
            {
                throw new ReceiptApiException(412, "base_revision_mismatch");
            }

            if (mode == "Discrepancy")
            {
                if (!await MayConfirmDiscrepancyAsync(token))
                    throw new ReceiptApiException(403, "receipt_discrepancy_forbidden");
                if (reason is null) throw new ReceiptApiException(422, "receipt_discrepancy_reason_required");
            }

            var (snapshot, amounts, review) = await ReviewDraftAsync(receipt, draft, attestation, token);
            if (mode == "Normal" ? !review.CanConfirmNormally : !review.CanConfirmWithException)
                throw new ReceiptConfirmationBlocked(review);

            var prior = receipt.PublishedRevisionId is { } previous ? await ReadRevisionAsync(receiptId, previous, token) : null;
            await ValidateLineageAsync(prior, snapshot, lineage, token);
            var now = clock.GetUtcNow();
            var revision = new ReceiptRevision
            {
                Id = Guid.NewGuid(), WorkspaceId = Workspace, ReceiptId = receiptId,
                PreviousRevisionId = prior?.Id, PublishedFromDraftId = draft.Id,
                RevisionNumber = (prior?.RevisionNumber ?? 0) + 1, PublishedByUserId = actor.UserId, PublishedAt = now,
                Reason = reason, ReconciliationStatus = mode == "Normal" ? ReconciliationStatus.Reconciled : ReconciliationStatus.Discrepancy,
                StoreId = draft.StoreId, MerchantName = draft.MerchantName, MerchantAddress = draft.MerchantAddress,
                MerchantVatNumber = draft.MerchantVatNumber, ReceiptNumber = draft.ReceiptNumber, PurchaseDate = draft.PurchaseDate!.Value,
                PurchaseTime = draft.PurchaseTime, TimeZone = draft.TimeZone, Currency = draft.Currency!,
                DeclaredTotal = draft.DeclaredTotal!.Value, ComputedDue = amounts.ComputedDue!.Value,
                FiscalFingerprint = draft.FiscalFingerprint
            };
            db.ReceiptRevisions.Add(revision);
            await db.SaveChangesAsync(token);
            var publishedLines = snapshot.CopyTo(db, revision.Id, published: true, amounts.LineAmounts);
            await db.SaveChangesAsync(token);

            foreach (var row in lineage)
            {
                db.ReceiptLineage.Add(new ReceiptLineLineage
                {
                    WorkspaceId = Workspace, ReceiptId = receipt.Id, RevisionId = revision.Id,
                    OldLineIdentityId = row.OldLineIdentityId, NewLineIdentityId = row.NewLineIdentityId,
                    Relation = Enum.Parse<LineageRelation>(row.Relation!), Reason = row.Reason!
                });
            }
            await WithdrawSourcesAsync(receiptId, "ReceiptRevisionSuperseded", now, token);
            await RecordSourcesAsync(revision, publishedLines, now, token);
            fenced = await ProcessingJobStore.FenceReceiptAsync(db, receipt.Id, draft.Id, now, token);
            FinishDraft(draft, ReceiptDraftStatus.Published, now);
            receipt.PublishedRevisionId = revision.Id;
            receipt.WorkingDraftId = null;
            receipt.Status = ReceiptStatus.Active;
            receipt.Version++;
            AddAudit(receipt, draft, revision.Id, ReceiptLifecycleAction.Confirmed, reason, attestation, now);
            return new ReceiptOperationResult<ReceiptConfirmedResponse>(201, RevisionLocation(receipt.Id, revision.Id), receipt.Version,
                new ReceiptConfirmedResponse(receipt.Id, receipt.Version, revision.Id, revision.RevisionNumber,
                    revision.ReconciliationStatus.ToString()));
        }, ct);
        await InterruptAsync(fenced, ct);
        return response;
    }

    internal async Task<ReceiptOperationResult<ReceiptNextDraftResponse>> StartDraftAsync(Guid receiptId, bool reprocess,
        ReceiptReasonInput input, long expected, string key, CancellationToken ct)
    {
        var reason = RequireReason(input);
        var payload = ReceiptInput.Hash(new { receiptId, expected, reason });
        Guid[] fenced = [];
        var response = await idempotency.RunAsync(reprocess ? "reprocess" : "revise", key, payload, async token =>
        {
            var receipt = await intake.LockReceiptAsync(receiptId, token);
            ReceiptWorkflow.EnsureVersion(receipt.Version, expected);
            RejectVoided(receipt);
            var published = receipt.PublishedRevisionId is { } id ? await ReadRevisionAsync(receiptId, id, token) : null;
            if (!reprocess && published is null) throw new ReceiptApiException(409, "published_revision_required");
            if (!reprocess && receipt.WorkingDraftId.HasValue) throw new ReceiptApiException(409, "working_draft_exists");
            var previous = receipt.WorkingDraftId is { } working ? await intake.LockDraftAsync(receiptId, working, token) : null;
            var imageDraftId = previous?.Id ?? published?.PublishedFromDraftId;
            var images = await ReadImagesAsync(receiptId, imageDraftId, token);
            var queue = reprocess ? services.GetService<ReceiptProcessingQueue>()
                ?? throw new ReceiptApiException(503, "processing_unavailable") : null;
            if (reprocess && images.Length == 0) throw new ReceiptApiException(422, "reprocess_requires_images");
            var now = clock.GetUtcNow();
            if (previous is not null)
            {
                fenced = await ProcessingJobStore.FenceReceiptAsync(db, receiptId, previous.Id, now, token);
                FinishDraft(previous, ReceiptDraftStatus.Superseded, now);
                await db.SaveChangesAsync(token);
            }
            var draft = new ReceiptDraft
            {
                Id = Guid.NewGuid(), WorkspaceId = Workspace, ReceiptId = receiptId, BasePublishedRevisionId = published?.Id,
                PreviousWorkingDraftId = previous?.Id, Status = reprocess ? ReceiptDraftStatus.Processing : ReceiptDraftStatus.Draft,
                CreatedAt = now, UpdatedAt = now
            };
            if (!reprocess)
            {
                CopyHeader(published!, draft);
            }
            db.ReceiptDrafts.Add(draft);
            await db.SaveChangesAsync(token);
            foreach (var image in images)
            {
                db.ReceiptImages.Add(new ReceiptImage
                {
                    Id = Guid.NewGuid(), WorkspaceId = Workspace, ReceiptId = receiptId, DraftId = draft.Id,
                    PageIndex = image.PageIndex, Data = image.Data
                });
            }
            if (!reprocess)
            {
                var snapshot = await ReceiptSnapshot.ReadAsync(db, receiptId, published!.Id, published: true, token);
                snapshot.CopyTo(db, draft.Id, published: false);
            }
            receipt.WorkingDraftId = draft.Id;
            receipt.Version++;
            var jobId = queue is null ? (Guid?)null : await queue.AddAsync(draft, actor.UserId, token);
            AddAudit(receipt, draft, published?.Id, reprocess ? ReceiptLifecycleAction.Reprocessed : ReceiptLifecycleAction.Revised,
                reason, null, now);
            return new ReceiptOperationResult<ReceiptNextDraftResponse>(reprocess ? 202 : 201,
                jobId.HasValue ? $"/api/v1/jobs/{jobId}" : DraftLocation(receipt.Id, draft.Id), receipt.Version,
                new ReceiptNextDraftResponse(receipt.Id, receipt.Version, draft.Id, draft.Version, published?.Id, jobId, previous?.Id));
        }, ct);

        await InterruptAsync(fenced, ct);
        if (response.Body.JobId is { } queued && services.GetService<ReceiptProcessingQueue>() is { } dispatcher)
        {
            await dispatcher.DispatchAfterCommitAsync(queued, ct);
        }
        return response;
    }

    internal async Task<ReceiptOperationResult<ReceiptLifecycleResponse>> EndAsync(Guid receiptId, Guid? draftId,
        ReceiptReasonInput input, long expected, string key, CancellationToken ct)
    {
        var reason = RequireReason(input);
        var payload = ReceiptInput.Hash(new { receiptId, draftId, expected, reason });
        Guid[] fenced = [];
        var result = await idempotency.RunAsync(draftId.HasValue ? "cancel-draft" : "void", key, payload, async token =>
        {
            var receipt = await intake.LockReceiptAsync(receiptId, token);
            RejectVoided(receipt);
            ReceiptDraft? draft = null;
            if (draftId is { } cancel)
            {
                draft = await intake.LockDraftAsync(receiptId, cancel, token);
                ReceiptWorkflow.EnsureVersion(draft.Version, expected);
                if (receipt.WorkingDraftId != draft.Id) throw new ReceiptApiException(409, "draft_not_editable");
            }
            else
            {
                ReceiptWorkflow.EnsureVersion(receipt.Version, expected);
                if (receipt.WorkingDraftId is { } working) draft = await intake.LockDraftAsync(receiptId, working, token);
            }
            var now = clock.GetUtcNow();
            fenced = await ProcessingJobStore.FenceReceiptAsync(db, receiptId, draftId, now, token);
            if (draft is not null) FinishDraft(draft, ReceiptDraftStatus.Cancelled, now);
            receipt.WorkingDraftId = null;
            receipt.Version++;
            if (!draftId.HasValue)
            {
                receipt.Status = ReceiptStatus.Voided;
                await WithdrawSourcesAsync(receiptId, "ReceiptVoided", now, token);
            }
            AddAudit(receipt, draft, receipt.PublishedRevisionId,
                draftId.HasValue ? ReceiptLifecycleAction.DraftCancelled : ReceiptLifecycleAction.Voided, reason, null, now);
            return new ReceiptOperationResult<ReceiptLifecycleResponse>(200, $"/api/v1/receipts/{receiptId}", receipt.Version,
                new ReceiptLifecycleResponse(receipt.Id, receipt.Version, receipt.Status.ToString(),
                    receipt.PublishedRevisionId, receipt.WorkingDraftId));
        }, ct);
        await InterruptAsync(fenced, ct);
        return result;
    }

    private async Task<(ReceiptSnapshot Snapshot, ReceiptLedgerResult Ledger, ReceiptReviewResponse Review)> ReviewDraftAsync(Receipt receipt,
        ReceiptDraft draft, string? attestation, CancellationToken ct)
    {
        var snapshot = (await ReceiptSnapshot.ReadAsync(db, receipt.Id, draft.Id, published: false, ct)).WithManualComponents(draft);
        var coverage = attestation is not null || await HasCoverageAsync(draft, snapshot, ct);
        var duplicate = (await intake.DuplicateAsync(draft, ct))?.Pending == true;
        var ledger = snapshot.Evaluate(draft, coverage, duplicate, paymentsComplete: false);
        var editable = receipt.WorkingDraftId == draft.Id && receipt.Status != ReceiptStatus.Voided &&
            draft.Status is ReceiptDraftStatus.Draft or ReceiptDraftStatus.NeedsReview or ReceiptDraftStatus.Failed;
        return (snapshot, ledger, new ReceiptReviewResponse(draft.Version, draft.BasePublishedRevisionId, ledger.Status.ToString(),
            coverage, editable && ledger.CanConfirmNormally, editable && ledger.CanConfirmWithException,
            actor.HasCapability(AccountCapability.ConfirmReceiptDiscrepancy), ReceiptInput.Format(ledger.ComputedDue, 2),
            ReceiptInput.Format(ledger.DeclaredTotalDifference, 2), ReceiptInput.Format(ledger.AppliedPaymentTotal, 2),
            ledger.Issues.Select(issue => new ReceiptIssueView(issue.Code.ToString(), issue.Severity.ToString(), issue.EntityId,
                ReceiptInput.Format(issue.ExpectedAmount, 2), ReceiptInput.Format(issue.ActualAmount, 2))).ToArray()));
    }

    private async Task<bool> HasCoverageAsync(ReceiptDraft draft, ReceiptSnapshot snapshot, CancellationToken ct)
    {
        if (snapshot.HasManualCoverage() &&
            !await db.ProcessingJobs.AnyAsync(row => row.ReceiptId == draft.ReceiptId && row.DraftId == draft.Id, ct))
        {
            return true;
        }

        return await db.ReceiptDraftExtractions.AnyAsync(row => row.ReceiptId == draft.ReceiptId && row.DraftId == draft.Id &&
            row.AppliedDraftVersion == draft.Version && row.CoverageComplete, ct);
    }

    private Task<bool> MayConfirmDiscrepancyAsync(CancellationToken ct)
        => db.Database.SqlQuery<bool>($"""
            SELECT true AS "Value" FROM personal.account_grants
            WHERE user_id = {actor.UserId} AND capability = 'ConfirmReceiptDiscrepancy' AND is_active
            FOR SHARE
            """).SingleOrDefaultAsync(ct);

    private async Task ValidateLineageAsync(ReceiptRevision? prior, ReceiptSnapshot snapshot, ReceiptLineageInput[] lineage,
        CancellationToken ct)
    {
        if (lineage.Length == 0) return;
        if (prior is null) throw new ReceiptApiException(422, "lineage_requires_previous_revision");
        var previous = await db.ReceiptLineVersions.Where(row => row.ReceiptId == prior.ReceiptId && row.RevisionId == prior.Id)
            .Select(row => row.LineIdentityId).ToArrayAsync(ct);
        var oldIds = previous.ToHashSet();
        var newIds = snapshot.Lines.Select(row => row.LineIdentityId).ToHashSet();
        if (lineage.Any(row => !oldIds.Contains(row.OldLineIdentityId) || newIds.Contains(row.OldLineIdentityId) ||
                !newIds.Contains(row.NewLineIdentityId) || oldIds.Contains(row.NewLineIdentityId)) ||
            lineage.GroupBy(row => row.OldLineIdentityId).Any(group =>
                group.Count() != 1 && group.Any(row => row.Relation != "Split") ||
                group.Count() == 1 && group.First().Relation == "Split") ||
            lineage.GroupBy(row => row.NewLineIdentityId).Any(group =>
                group.Count() != 1 && group.Any(row => row.Relation != "Merge") ||
                group.Count() == 1 && group.First().Relation == "Merge"))
        {
            throw new ReceiptApiException(422, "invalid_receipt_lineage");
        }
    }

    private static ReceiptLineageInput[] NormalizeLineage(ReceiptLineageInput[]? input)
    {
        if (input is null) return [];
        if (input.Length > 500) throw new ReceiptApiException(422, "receipt_lineage_limit");
        var pairs = new HashSet<(Guid, Guid)>();
        return input.Select(row =>
        {
            if (row is null || row.OldLineIdentityId == Guid.Empty || row.NewLineIdentityId == Guid.Empty ||
                !pairs.Add((row.OldLineIdentityId, row.NewLineIdentityId)))
                throw new ReceiptApiException(422, "invalid_receipt_lineage");
            return row with
            {
                Relation = ReceiptInput.ParseEnum<LineageRelation>(row.Relation).ToString(),
                Reason = ReceiptInput.Text(row.Reason, 400) ?? throw new ReceiptApiException(422, "lineage_reason_required")
            };
        }).OrderBy(row => row.OldLineIdentityId).ThenBy(row => row.NewLineIdentityId).ToArray();
    }

    internal async Task RecordSourcesAsync(ReceiptRevision revision, ReceiptLineVersion[] lines, DateTimeOffset now, CancellationToken ct)
    {
        var ids = lines.Where(row => row.ProductId.HasValue).Select(row => row.ProductId!.Value).Distinct().ToArray();
        var products = await db.CommercialProducts.Where(row => ids.Contains(row.Id) && row.Status == CatalogStatus.Verified)
            .Select(row => row.Id).ToArrayAsync(ct);
        var verifiedProducts = products.ToHashSet();
        var verifiedStore = revision.StoreId is { } store && await db.Stores.AnyAsync(row => row.Id == store && row.IsVerified, ct);
        var authorization = await db.ContributionAuthorizations.AsNoTracking().SingleOrDefaultAsync(row =>
            row.Type == ContributionType.Price && row.IsCurrent && row.ScopeId == null, ct);
        foreach (var line in lines.Where(row => row.Kind == ReceiptLineKind.Product))
        {
            var (status, reason) = revision.ReconciliationStatus != ReconciliationStatus.Reconciled
                ? (PriceSourceStatus.Ineligible, "ReceiptDiscrepancy")
                : !verifiedStore || line.ProductId is not { } product || !verifiedProducts.Contains(product)
                    ? (PriceSourceStatus.PendingIdentity, "VerifiedIdentityRequired")
                    : authorization?.IsAuthorized != true
                        ? (PriceSourceStatus.PendingAuthorization, "PriceOptInRequired")
                        : (PriceSourceStatus.PendingReview, "MarketDerivationPending");
            db.PriceObservationSources.Add(new PriceObservationSource
            {
                Id = Guid.NewGuid(), WorkspaceId = Workspace, ReceiptId = revision.ReceiptId, RevisionId = revision.Id,
                LineIdentityId = line.LineIdentityId, LineVersionId = line.Id, AuthorizationId = authorization?.Id,
                RuleVersion = "price-rule-v1", Status = status, Reason = reason, UpdatedAt = now
            });
        }
    }

    internal Task<int> WithdrawSourcesAsync(Guid receiptId, string reason, DateTimeOffset now, CancellationToken ct)
        => db.PriceObservationSources.Where(row => row.ReceiptId == receiptId && row.Status != PriceSourceStatus.Withdrawn)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, PriceSourceStatus.Withdrawn)
                .SetProperty(row => row.Reason, reason).SetProperty(row => row.UpdatedAt, now), ct);

    private void AddAudit(Receipt receipt, ReceiptDraft? draft, Guid? revisionId, ReceiptLifecycleAction action,
        string? reason, string? attestation, DateTimeOffset now)
        => db.ReceiptLifecycleAudits.Add(new ReceiptLifecycleAudit
        {
            Id = Guid.NewGuid(), WorkspaceId = Workspace, ReceiptId = receipt.Id, ActorId = actor.UserId,
            DraftId = draft?.Id, DraftVersion = draft?.Version, RevisionId = revisionId, ReceiptVersion = receipt.Version,
            Action = action, Reason = reason, CoverageAttestation = attestation, CreatedAt = now
        });

    private async Task InterruptAsync(Guid[] ids, CancellationToken ct)
    {
        if (ids.Length > 0 && services.GetService<ReceiptProcessingQueue>() is { } queue)
            await queue.InterruptAfterCommitAsync(ids, ct);
    }

    private async Task<Receipt> ReadReceiptAsync(Guid id, CancellationToken ct)
        => await db.Receipts.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct)
            ?? throw new ReceiptApiException(404, "not_found");

    private async Task<ReceiptRevision> ReadRevisionAsync(Guid receiptId, Guid revisionId, CancellationToken ct)
        => await db.ReceiptRevisions.AsNoTracking().SingleOrDefaultAsync(row => row.ReceiptId == receiptId && row.Id == revisionId, ct)
            ?? throw new ReceiptApiException(404, "not_found");

    private Task<ReceiptImage[]> ReadImagesAsync(Guid receiptId, Guid? draftId, CancellationToken ct)
        => draftId is { } id ? db.ReceiptImages.AsNoTracking().Where(row => row.ReceiptId == receiptId && row.DraftId == id)
            .OrderBy(row => row.PageIndex).ToArrayAsync(ct) : Task.FromResult(Array.Empty<ReceiptImage>());

    private static void CopyHeader(ReceiptRevision source, ReceiptDraft draft)
    {
        draft.StoreId = source.StoreId;
        draft.MerchantName = source.MerchantName;
        draft.MerchantAddress = source.MerchantAddress;
        draft.MerchantVatNumber = source.MerchantVatNumber;
        draft.ReceiptNumber = source.ReceiptNumber;
        draft.PurchaseDate = source.PurchaseDate;
        draft.PurchaseTime = source.PurchaseTime;
        draft.TimeZone = source.TimeZone;
        draft.Currency = source.Currency;
        draft.DeclaredTotal = source.DeclaredTotal;
        draft.FiscalFingerprint = source.FiscalFingerprint;
    }

    private static void FinishDraft(ReceiptDraft draft, ReceiptDraftStatus status, DateTimeOffset now)
    {
        draft.Status = status;
        draft.Version++;
        draft.UpdatedAt = now;
    }

    private static void RejectVoided(Receipt receipt)
    {
        if (receipt.Status == ReceiptStatus.Voided) throw new ReceiptApiException(409, "receipt_voided");
    }

    private static string RequireReason(ReceiptReasonInput input)
        => ReceiptInput.Text(input.Reason, 400) ?? throw new ReceiptApiException(422, "receipt_reason_required");

    private static string RevisionLocation(Guid receiptId, Guid revisionId) => $"/api/v1/receipts/{receiptId}/revisions/{revisionId}";
    private static string DraftLocation(Guid receiptId, Guid draftId) => $"/api/v1/receipts/{receiptId}/drafts/{draftId}";
}

internal sealed class ReceiptConfirmationBlocked(ReceiptReviewResponse review) : Exception("confirmation_requires_review")
{
    public ReceiptReviewResponse Review { get; } = review;
}

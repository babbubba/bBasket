using System.Text.Json;
using bBasket.Api.Security;
using bBasket.Domain.Nutrition;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

/// <summary>
/// The owner's side of nutrition: private captures (manual here, photo in T31) holding a validated draft table, and the
/// submission of a finished table as a Nutrition proposal through the shared proposal machinery (current Nutrition
/// authorization required). Captures and their images are visible to their workspace only; the query filter scopes every
/// read, so another workspace or a curator gets 404.
/// </summary>
internal sealed class NutritionCaptureService(BasketDbContext db, PrivateWriter writer, ProposalService proposals, RequestActor actor,
    TimeProvider clock)
{
    private static readonly NutritionProfileData Empty = new(null, []);

    // ---- Reads -------------------------------------------------------------------------------------------------

    public async Task<NutritionCaptureView[]> ListAsync(Guid? productId, int? limit, CancellationToken ct)
    {
        var take = limit switch { null => 50, >= 1 and <= 100 => limit.Value, _ => throw new CatalogApiException(422, "invalid_limit") };
        var rows = db.NutritionCaptures.AsNoTracking().Where(row => row.Status != NutritionCaptureStatus.Discarded);
        if (productId is { } product) rows = rows.Where(row => row.ProductId == product);
        var captures = await rows.OrderByDescending(row => row.UpdatedAt).ThenBy(row => row.Id).Take(take).ToArrayAsync(ct);
        var views = new List<NutritionCaptureView>();
        foreach (var capture in captures) views.Add(await ViewAsync(capture, ct));
        return views.ToArray();
    }

    public async Task<NutritionCaptureView?> GetAsync(Guid id, CancellationToken ct)
    {
        var capture = await db.NutritionCaptures.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id && row.Status != NutritionCaptureStatus.Discarded, ct);
        return capture is null ? null : await ViewAsync(capture, ct);
    }

    // ---- Create / update / discard -----------------------------------------------------------------------------

    public Task<NutritionCaptureView> CreateAsync(NutritionCaptureInput input, CancellationToken ct)
        => CreateAsync(input, NutritionOrigin.Manual, null, ct);

    /// <summary>Also the entry point of the photo path (T31), which passes its origin and extraction job.</summary>
    internal Task<NutritionCaptureView> CreateAsync(NutritionCaptureInput input, NutritionOrigin origin, Guid? jobId, CancellationToken ct)
    {
        if ((input.ProductId is null) == (input.ProposalId is null)) throw new CatalogApiException(422, "product_or_proposal_required");
        if (input.FormatId is not null && input.ProductId is null) throw new CatalogApiException(422, "format_requires_product");
        var draft = ValidateDraft(input.Draft, requireComplete: false);
        return writer.RunAsync(async () =>
        {
            if (input.ProductId is { } product) await RequireVerifiedTargetAsync(product, input.FormatId, ct);
            else if (!await db.CatalogProposals.AnyAsync(row => row.Id == input.ProposalId && row.TargetType == ProposalTargetType.CommercialProduct, ct))
                throw new CatalogApiException(422, "unknown_proposal");

            var now = clock.GetUtcNow();
            var capture = new NutritionCapture
            {
                Id = Guid.NewGuid(), WorkspaceId = writer.Workspace, ProductId = input.ProductId, ProposalId = input.ProposalId,
                FormatId = input.FormatId, Status = NutritionCaptureStatus.Draft, Origin = origin, JobId = jobId,
                DraftJson = Serialize(draft.Profile), CreatedByUserId = actor.UserId, CreatedAt = now, UpdatedAt = now
            };
            db.NutritionCaptures.Add(capture);
            return ToView(capture, draft.Profile, draft.Warnings, null, null, 0);
        }, ct);
    }

    /// <summary>Replaces the draft (and format) of a capture. A capture whose review ended without approval reopens as Draft.</summary>
    public Task<NutritionCaptureView> UpdateAsync(Guid id, NutritionCaptureUpdateInput input, CancellationToken ct)
    {
        var draft = ValidateDraft(input.Draft, requireComplete: false);
        return writer.RunAsync(async () =>
        {
            var capture = await LockAsync(id, ct);
            if (input.ExpectedVersion is { } expected && expected != capture.Version) throw new CatalogApiException(412, "stale_version");
            await ReopenAsync(capture, ct);
            if (capture.Status != NutritionCaptureStatus.Draft) throw new CatalogApiException(409, "capture_not_editable");
            if (input.FormatId is not null && capture.ProductId is null) throw new CatalogApiException(422, "format_requires_product");
            if (input.FormatId is { } format && format != capture.FormatId) await RequireVerifiedTargetAsync(capture.ProductId!.Value, format, ct);

            capture.FormatId = input.FormatId;
            capture.DraftJson = Serialize(draft.Profile);
            Touch(capture);
            return await ViewAsync(capture, ct, draft);
        }, ct);
    }

    public Task DiscardAsync(Guid id, CancellationToken ct)
        => writer.RunAsync(async () =>
        {
            var capture = await LockAsync(id, ct);
            await ReopenAsync(capture, ct);
            if (capture.Status == NutritionCaptureStatus.Submitted) throw new CatalogApiException(409, "capture_not_editable");
            capture.Status = NutritionCaptureStatus.Discarded;
            Touch(capture);
            return true;
        }, ct);

    // ---- Submit ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Builds the Nutrition proposal (one item, global ids only, the capture as private evidence) and submits it for curator
    /// review. Without a current Nutrition authorization nothing is created (403). Submitting again is a no-op.
    /// </summary>
    public Task<NutritionCaptureView> SubmitAsync(Guid id, long? expectedVersion, CancellationToken ct)
        => writer.RunAsync(async () =>
        {
            var capture = await LockAsync(id, ct);
            if (expectedVersion is { } expected && expected != capture.Version) throw new CatalogApiException(412, "stale_version");

            if (capture.Status == NutritionCaptureStatus.Submitted)
            {
                var status = await db.CatalogProposalBundles.AsNoTracking().Where(row => row.Id == capture.BundleId)
                    .Select(row => (ProposalStatus?)row.Status).SingleOrDefaultAsync(ct);
                // A bundle sent back to Draft (authorization revoked) is submitted again; any other state is reported as it is.
                if (status == ProposalStatus.Draft) await proposals.SubmitAsync(capture.BundleId!.Value, null, ct);
                else if (status is ProposalStatus.Rejected or ProposalStatus.Conflicting or ProposalStatus.Withdrawn)
                    throw new CatalogApiException(409, "bundle_decided");
                return await ViewAsync(capture, ct);
            }

            var draft = ValidateDraft(JsonSerializer.Deserialize<NutritionProfileData>(capture.DraftJson, ProposalPayloads.Json)!, complete: true);
            var productId = capture.ProductId ?? await ApprovedProductAsync(capture.ProposalId!.Value, ct);

            var payload = new NutritionPayload(new PayloadRef(null, productId),
                capture.FormatId is { } format ? new PayloadRef(null, format) : null, capture.Origin.ToString(), draft.Profile);
            var item = new ParsedProposal("n", ProposalTargetType.NutritionProfile, payload, [], null, null,
                EvidenceKinds.NutritionCapture, capture.Id);
            var fingerprints = new Dictionary<string, string> { ["n"] = ProposalPayloads.Fingerprint(item.Type, payload, new Dictionary<string, string>()) };
            var (bundle, _) = await proposals.CreateParsedAsync([item], fingerprints, ProposalPayloads.BundleFingerprint(fingerprints.Values), ct);
            // Throws 403 authorization_required (and rolls everything back) when the workspace has not authorized Nutrition.
            await proposals.SubmitAsync(bundle.Id, null, ct);

            capture.BundleId = bundle.Id;
            capture.Status = NutritionCaptureStatus.Submitted;
            capture.SubmittedAt = clock.GetUtcNow();
            Touch(capture);
            return await ViewAsync(capture, ct);
        }, ct);

    // ---- Helpers -----------------------------------------------------------------------------------------------

    private async Task<NutritionCapture> LockAsync(Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"""
            SELECT 1 FROM personal.nutrition_captures WHERE id = {id} AND workspace_id = {writer.Workspace} FOR UPDATE
            """, ct);
        return await db.NutritionCaptures.SingleOrDefaultAsync(row => row.Id == id && row.Status != NutritionCaptureStatus.Discarded, ct)
               ?? throw new CatalogApiException(404, "not_found");
    }

    /// <summary>A submitted capture whose bundle was rejected, reported as conflicting, withdrawn or sent back to Draft can be edited again.</summary>
    private async Task ReopenAsync(NutritionCapture capture, CancellationToken ct)
    {
        if (capture.Status != NutritionCaptureStatus.Submitted) return;
        var status = await db.CatalogProposalBundles.AsNoTracking().Where(row => row.Id == capture.BundleId)
            .Select(row => (ProposalStatus?)row.Status).SingleOrDefaultAsync(ct);
        if (status is not (ProposalStatus.Draft or ProposalStatus.Rejected or ProposalStatus.Conflicting or ProposalStatus.Withdrawn)) return;
        if (status == ProposalStatus.Draft) await proposals.WithdrawAsync(capture.BundleId!.Value, null, ct);
        capture.Status = NutritionCaptureStatus.Draft;
        capture.BundleId = null;
        capture.SubmittedAt = null;
    }

    private async Task RequireVerifiedTargetAsync(Guid productId, Guid? formatId, CancellationToken ct)
    {
        var status = await CatalogRecordSql.LockAsync(db, ProposalTargetType.CommercialProduct, productId, exclusive: false, ct)
                     ?? throw new CatalogApiException(422, "unknown_catalog_reference");
        if (status != CatalogStatus.Verified) throw new CatalogApiException(422, "reference_not_verified");
        if (formatId is not { } format) return;
        var formatStatus = await db.ProductFormats.AsNoTracking().Where(row => row.Id == format && row.ProductId == productId)
            .Select(row => (CatalogStatus?)row.Status).SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(422, "format_product_mismatch");
        if (formatStatus != CatalogStatus.Verified) throw new CatalogApiException(422, "reference_not_verified");
    }

    /// <summary>A capture of a private product proposal can be submitted once a curator approved that product.</summary>
    private async Task<Guid> ApprovedProductAsync(Guid proposalId, CancellationToken ct)
        => await db.CatalogProposals.AsNoTracking().Where(row => row.Id == proposalId && row.TargetType == ProposalTargetType.CommercialProduct &&
                row.Status == ProposalStatus.Approved).Select(row => row.ApprovedCanonicalId).SingleOrDefaultAsync(ct)
           ?? throw new CatalogApiException(409, "product_unresolved");

    private static NutritionValidationResult ValidateDraft(NutritionDraftInput? input, bool requireComplete)
    {
        try
        {
            return NutritionValidator.Validate(input ?? new NutritionDraftInput(null, []), requireComplete);
        }
        catch (NutritionValidationException exception)
        {
            throw new CatalogApiException(422, exception.Code);
        }
    }

    /// <summary>Re-validates a stored (already normalized) table, for example before it becomes a proposal.</summary>
    private static NutritionValidationResult ValidateDraft(NutritionProfileData stored, bool complete)
        => ValidateDraft(new NutritionDraftInput(stored.ValidFrom, stored.Bases.Select(basis => new NutritionBasisInput(basis.Kind.ToString(),
            basis.BaseQuantity, basis.BaseUnit, basis.Label, basis.Values.Select(value => new NutritionValueInput(value.Nutrient, value.Value,
                value.Bound, value.Unit, value.Qualifier.ToString(), value.OriginalText)).ToArray())).ToArray()), complete);

    private static string Serialize(NutritionProfileData profile) => JsonSerializer.Serialize(profile, ProposalPayloads.Json);

    private void Touch(NutritionCapture capture)
    {
        capture.Version++;
        capture.UpdatedAt = clock.GetUtcNow();
    }

    private async Task<NutritionCaptureView> ViewAsync(NutritionCapture capture, CancellationToken ct, NutritionValidationResult? known = null)
    {
        var draft = known?.Profile ?? JsonSerializer.Deserialize<NutritionProfileData>(capture.DraftJson, ProposalPayloads.Json) ?? Empty;
        var warnings = known?.Warnings ?? NutritionValidator.Check(draft);
        string? bundleStatus = null;
        Guid? profile = null;
        if (capture.BundleId is { } bundle)
        {
            bundleStatus = (await db.CatalogProposalBundles.AsNoTracking().Where(row => row.Id == bundle).Select(row => (ProposalStatus?)row.Status)
                .SingleOrDefaultAsync(ct))?.ToString();
            profile = await db.CatalogProposals.AsNoTracking().Where(row => row.BundleId == bundle && row.Status == ProposalStatus.Approved)
                .Select(row => row.ApprovedCanonicalId).SingleOrDefaultAsync(ct);
        }
        var images = await db.NutritionImages.AsNoTracking().CountAsync(row => row.CaptureId == capture.Id, ct);
        return ToView(capture, draft, warnings, bundleStatus, profile, images);
    }

    private static NutritionCaptureView ToView(NutritionCapture capture, NutritionProfileData draft, NutritionWarning[] warnings,
        string? bundleStatus, Guid? profile, int images)
        => new(capture.Id, capture.ProductId, capture.ProposalId, capture.FormatId, capture.Status.ToString(), capture.Origin.ToString(),
            capture.Version, capture.CreatedAt, capture.UpdatedAt, capture.SubmittedAt, capture.BundleId, bundleStatus, profile, images,
            draft, warnings);
}

/// <summary>Approved global nutrition of a product (Verified versions only, no private references).</summary>
internal sealed class NutritionReads(BasketDbContext db, TimeProvider clock)
{
    public async Task<NutritionProfileView[]?> ForProductAsync(Guid productId, bool includeHistory, CancellationToken ct)
    {
        var status = await CatalogRecordSql.StatusAsync(db, ProposalTargetType.CommercialProduct, productId, ct);
        if (status != nameof(CatalogStatus.Verified)) return null;
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var profiles = db.NutritionProfiles.AsNoTracking().Where(row => row.ProductId == productId && row.Status == CatalogStatus.Verified);
        if (!includeHistory) profiles = profiles.Where(row => row.ValidFrom <= today && (row.ValidTo == null || row.ValidTo > today));
        var rows = await profiles.OrderBy(row => row.FormatId).ThenByDescending(row => row.Version).ToArrayAsync(ct);
        var ids = rows.Select(row => row.Id).ToArray();
        var bases = (await db.NutritionBases.AsNoTracking().Where(row => ids.Contains(row.ProfileId)).OrderBy(row => row.Position).ToArrayAsync(ct))
            .ToLookup(row => row.ProfileId);
        var basisIds = bases.SelectMany(group => group).Select(row => row.Id).ToArray();
        var values = (await db.NutritionValues.AsNoTracking().Where(row => basisIds.Contains(row.BasisId)).ToArrayAsync(ct))
            .OrderBy(row => row.Nutrient, StringComparer.Ordinal).ToLookup(row => row.BasisId);
        return rows.Select(profile => new NutritionProfileView(profile.Id, profile.ProductId, profile.FormatId, profile.Version,
            profile.Status.ToString(), profile.ValidFrom, profile.ValidTo, profile.SourceKind.ToString(), bases[profile.Id].Select(basis =>
                new NutritionBasisView(basis.Kind.ToString(), basis.BaseQuantity, basis.BaseUnit, basis.Label, values[basis.Id].Select(value =>
                    new NutritionValueView(value.Nutrient, value.Value, value.Bound, value.Unit, value.Qualifier.ToString(),
                        value.OriginalText)).ToArray())).ToArray())).ToArray();
    }
}

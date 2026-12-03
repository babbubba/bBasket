using System.Text.Json;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

/// <summary>
/// The proposing workspace's side of the curator flow: private bundles of typed proposals with dependencies by local key,
/// deduplicated inside the workspace, submitted only with a current authorization per type. Ordinary users only propose.
/// </summary>
internal sealed class ProposalService(BasketDbContext db, PrivateWriter writer, Security.RequestActor actor, TimeProvider clock)
{
    // ---- Reads (own workspace only; the query filter scopes every read) ----------------------------------------

    public async Task<ProposalBundleView[]> ListAsync(string? status, int? limit, CancellationToken ct)
    {
        var rows = db.CatalogProposalBundles.AsNoTracking().AsQueryable();
        if (status is not null)
        {
            if (!Enum.TryParse<ProposalStatus>(status, false, out var parsed) || !Enum.IsDefined(parsed))
                throw new CatalogApiException(422, "invalid_status");
            rows = rows.Where(row => row.Status == parsed);
        }
        var bundles = await rows.OrderByDescending(row => row.CreatedAt).ThenBy(row => row.Id).Take(Limit(limit)).ToArrayAsync(ct);
        var ids = bundles.Select(row => row.Id).ToArray();
        var rowsRead = await db.CatalogProposals.AsNoTracking().Where(row => ids.Contains(row.BundleId)).ToArrayAsync(ct);
        var receipts = await EvidenceReceiptsAsync(rowsRead, ct);
        var proposals = rowsRead.ToLookup(row => row.BundleId);
        return bundles.Select(bundle => ToView(bundle, proposals[bundle.Id].ToArray(), receipts)).ToArray();
    }

    public async Task<ProposalBundleView?> GetAsync(Guid id, CancellationToken ct)
    {
        var bundle = await db.CatalogProposalBundles.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, ct);
        if (bundle is null) return null;
        var rowsRead = await db.CatalogProposals.AsNoTracking().Where(row => row.BundleId == id).ToArrayAsync(ct);
        return ToView(bundle, rowsRead, await EvidenceReceiptsAsync(rowsRead, ct));
    }

    /// <summary>Receipt of each ReceiptLine evidence (line identities are workspace-scoped by the query filter).</summary>
    private async Task<IReadOnlyDictionary<Guid, Guid>> EvidenceReceiptsAsync(CatalogProposal[] rows, CancellationToken ct)
    {
        var lines = rows.Where(row => row.EvidenceKind == EvidenceKinds.ReceiptLine && row.EvidenceId is not null)
            .Select(row => row.EvidenceId!.Value).Distinct().ToArray();
        if (lines.Length == 0) return new Dictionary<Guid, Guid>();
        return await db.ReceiptLineIdentities.AsNoTracking().Where(row => lines.Contains(row.Id))
            .ToDictionaryAsync(row => row.Id, row => row.ReceiptId, ct);
    }

    // ---- Create ------------------------------------------------------------------------------------------------

    /// <summary>Creates a Draft bundle, or returns the open bundle of this workspace with the same normalized content.</summary>
    public async Task<(ProposalBundleView View, bool Created)> CreateAsync(ProposalBundleInput input, CancellationToken ct)
    {
        var parsed = ParseBundle(input.Items, out var fingerprints, out var bundleFingerprint);
        return await CreateParsedAsync(parsed, fingerprints, bundleFingerprint, ct);
    }

    /// <summary>Persists already parsed items (also used by the nutrition capture, whose items are built by code, not parsed).</summary>
    internal async Task<(ProposalBundleView View, bool Created)> CreateParsedAsync(ParsedProposal[] parsed,
        Dictionary<string, string> fingerprints, string bundleFingerprint, CancellationToken ct)
    {
        return await writer.RunAsync(async () =>
        {
            var workspace = writer.Workspace;
            foreach (var item in parsed) await ValidateGlobalReferencesAsync(db, item.Payload, item.TargetCanonicalId, item.Type, ct);
            foreach (var evidence in parsed.Where(item => item.EvidenceId is not null))
            {
                var exists = evidence.EvidenceKind switch
                {
                    EvidenceKinds.ReceiptLine => await db.ReceiptLineIdentities.AnyAsync(row => row.Id == evidence.EvidenceId, ct),
                    EvidenceKinds.NutritionCapture => await db.NutritionCaptures.AnyAsync(row => row.Id == evidence.EvidenceId, ct),
                    _ => await db.Receipts.AnyAsync(row => row.Id == evidence.EvidenceId, ct)
                };
                if (!exists) throw new CatalogApiException(422, "unknown_evidence");
            }

            var open = await db.CatalogProposalBundles.AsNoTracking().Where(row => row.Fingerprint == bundleFingerprint &&
                (row.Status == ProposalStatus.Draft || row.Status == ProposalStatus.Submitted)).SingleOrDefaultAsync(ct);
            if (open is not null) return (ToView(open, await db.CatalogProposals.AsNoTracking().Where(row => row.BundleId == open.Id).ToArrayAsync(ct)), false);

            var now = clock.GetUtcNow();
            var bundle = new CatalogProposalBundle
            {
                Id = Guid.NewGuid(), WorkspaceId = workspace, Status = ProposalStatus.Draft, Fingerprint = bundleFingerprint,
                RequiresCatalog = parsed.Any(item => item.Type.RequiredAuthorization() == ContributionType.Catalog),
                RequiresAlias = parsed.Any(item => item.Type.RequiredAuthorization() == ContributionType.Alias),
                RequiresNutrition = parsed.Any(item => item.Type.RequiredAuthorization() == ContributionType.Nutrition),
                CreatedByUserId = actor.UserId, CreatedAt = now
            };
            db.CatalogProposalBundles.Add(bundle);
            var proposals = parsed.Select(item => new CatalogProposal
            {
                Id = Guid.NewGuid(), WorkspaceId = workspace, BundleId = bundle.Id, LocalKey = item.Key, TargetType = item.Type,
                PayloadJson = JsonSerializer.Serialize(item.Payload, item.Payload.GetType(), ProposalPayloads.Json),
                Fingerprint = fingerprints[item.Key], DependsOn = item.DependsOn, TargetCanonicalId = item.TargetCanonicalId,
                ExpectedGlobalVersion = item.ExpectedGlobalVersion, Status = ProposalStatus.Draft, EvidenceKind = item.EvidenceKind,
                EvidenceId = item.EvidenceId, CreatedAt = now, UpdatedAt = now
            }).ToArray();
            db.CatalogProposals.AddRange(proposals);
            return (ToView(bundle, proposals), true);
        }, ct);
    }

    // ---- Submit / withdraw -------------------------------------------------------------------------------------

    /// <summary>Submit needs a current authorization for every type the bundle contains; the versions used are recorded.</summary>
    public Task<ProposalBundleView> SubmitAsync(Guid id, long? expectedVersion, CancellationToken ct)
        => writer.RunAsync(async () =>
        {
            var head = await db.CatalogProposalBundles.AsNoTracking().Where(row => row.Id == id)
                .Select(row => new { row.RequiresCatalog, row.RequiresAlias, row.RequiresNutrition }).SingleOrDefaultAsync(ct)
                ?? throw new CatalogApiException(404, "not_found");
            // Same order as revocation and approval: authorization rows first, then the bundle.
            var authorizations = await AuthorizationLocks.ShareAsync(db, writer.Workspace, head.RequiresCatalog, head.RequiresAlias, head.RequiresNutrition, ct);
            await LockBundleAsync(id, ct);
            var bundle = await db.CatalogProposalBundles.SingleOrDefaultAsync(row => row.Id == id, ct)
                ?? throw new CatalogApiException(404, "not_found");
            if (bundle.Status == ProposalStatus.Submitted) return await ViewAsync(bundle, ct);
            if (bundle.Status != ProposalStatus.Draft) throw new CatalogApiException(409, "bundle_not_draft");
            if (expectedVersion is { } expected && expected != bundle.Version) throw new CatalogApiException(412, "stale_version");

            var catalog = authorizations.GetValueOrDefault(ContributionType.Catalog);
            var alias = authorizations.GetValueOrDefault(ContributionType.Alias);
            var nutrition = authorizations.GetValueOrDefault(ContributionType.Nutrition);
            if ((bundle.RequiresCatalog && catalog is not { IsAuthorized: true }) || (bundle.RequiresAlias && alias is not { IsAuthorized: true }) ||
                (bundle.RequiresNutrition && nutrition is not { IsAuthorized: true }))
                throw new CatalogApiException(403, "authorization_required");

            var now = clock.GetUtcNow();
            Submit(bundle, bundle.RequiresCatalog ? catalog : null, bundle.RequiresAlias ? alias : null, now,
                nutrition: bundle.RequiresNutrition ? nutrition : null);
            foreach (var proposal in await db.CatalogProposals.Where(row => row.BundleId == id).ToArrayAsync(ct))
            {
                proposal.Status = ProposalStatus.Submitted;
                proposal.UpdatedAt = now;
            }
            return await ViewAsync(bundle, ct);
        }, ct);

    public Task<ProposalBundleView> WithdrawAsync(Guid id, long? expectedVersion, CancellationToken ct)
        => writer.RunAsync(async () =>
        {
            await LockBundleAsync(id, ct);
            var bundle = await db.CatalogProposalBundles.SingleOrDefaultAsync(row => row.Id == id, ct)
                ?? throw new CatalogApiException(404, "not_found");
            if (bundle.Status == ProposalStatus.Withdrawn) return await ViewAsync(bundle, ct);
            if (bundle.Status is ProposalStatus.Approved or ProposalStatus.Rejected) throw new CatalogApiException(409, "bundle_decided");
            if (expectedVersion is { } expected && expected != bundle.Version) throw new CatalogApiException(412, "stale_version");
            var now = clock.GetUtcNow();
            bundle.Status = ProposalStatus.Withdrawn;
            bundle.Version++;
            foreach (var proposal in await db.CatalogProposals.Where(row => row.BundleId == id).ToArrayAsync(ct))
            {
                proposal.Status = ProposalStatus.Withdrawn;
                proposal.UpdatedAt = now;
            }
            return await ViewAsync(bundle, ct);
        }, ct);

    /// <summary>The Submit transition (shared with the contextual flow, which applies it to a bundle it just created).</summary>
    internal static void Submit(CatalogProposalBundle bundle, AuthorizationRow? catalog, AuthorizationRow? alias, DateTimeOffset now,
        Guid? actorId = null, AuthorizationRow? nutrition = null)
    {
        bundle.Status = ProposalStatus.Submitted;
        bundle.Version++;
        bundle.SubmittedAt = now;
        bundle.SubmittedByUserId = actorId ?? bundle.CreatedByUserId;
        bundle.CatalogAuthorizationId = catalog?.Id;
        bundle.CatalogAuthorizationVersion = catalog?.Version;
        bundle.AliasAuthorizationId = alias?.Id;
        bundle.AliasAuthorizationVersion = alias?.Version;
        bundle.NutritionAuthorizationId = nutrition?.Id;
        bundle.NutritionAuthorizationVersion = nutrition?.Version;
    }

    // ---- Validation --------------------------------------------------------------------------------------------

    /// <summary>Parses every item, checks keys, dependency types and fingerprints; returns items in dependency order.</summary>
    internal static ParsedProposal[] ParseBundle(ProposalItemInput[]? items, out Dictionary<string, string> fingerprints,
        out string bundleFingerprint)
    {
        if (items is not { Length: > 0 }) throw new CatalogApiException(422, "proposal_items_required");
        if (items.Length > ProposalPayloads.MaxItems) throw new CatalogApiException(422, "too_many_proposal_items");
        var parsed = items.Select(item => ProposalPayloads.Parse(item ?? throw new CatalogApiException(422, "invalid_proposal_type")))
            .OrderBy(item => ProposalPayloads.Rank(item.Type)).ThenBy(item => item.Key, StringComparer.Ordinal).ToArray();
        var byKey = new Dictionary<string, ParsedProposal>(StringComparer.Ordinal);
        foreach (var item in parsed)
            if (!byKey.TryAdd(item.Key, item)) throw new CatalogApiException(422, "duplicate_proposal_key");

        foreach (var item in parsed)
        {
            foreach (var (reference, expected) in ProposalPayloads.TypedReferences(item.Payload))
            {
                if (reference.Key is null) continue;
                if (!byKey.TryGetValue(reference.Key, out var target) || target.Type != expected || target.Key == item.Key)
                    throw new CatalogApiException(422, "invalid_dependency");
            }
            // An identifier or alias that names a format and a product must mean the same product.
            PayloadRef? product = null, format = null;
            if (item.Payload is IdentifierPayload identifierPayload) (product, format) = (identifierPayload.Product, identifierPayload.Format);
            else if (item.Payload is AliasPayload aliasPayload) (product, format) = (aliasPayload.Product, aliasPayload.Format);
            if (product is not null && format is { Key: { } formatKey })
            {
                var formatProduct = ((FormatPayload)byKey[formatKey].Payload).Product;
                if (formatProduct != product) throw new CatalogApiException(422, "format_product_mismatch");
            }
            else if (product is { Key: not null } && format is { Id: not null })
                throw new CatalogApiException(422, "format_product_mismatch");
        }

        fingerprints = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in parsed) fingerprints[item.Key] = ProposalPayloads.Fingerprint(item.Type, item.Payload, fingerprints);
        if (fingerprints.Values.Distinct(StringComparer.Ordinal).Count() != fingerprints.Count)
            throw new CatalogApiException(422, "duplicate_proposal");
        bundleFingerprint = ProposalPayloads.BundleFingerprint(fingerprints.Values);
        return parsed;
    }

    /// <summary>Global ids inside a payload (and the target) must exist, be of the right kind and be Verified.</summary>
    internal static async Task ValidateGlobalReferencesAsync(BasketDbContext db, object payload, Guid? target, ProposalTargetType type,
        CancellationToken ct)
    {
        if (target is { } targetId && await CatalogRecordSql.LockAsync(db, type, targetId, exclusive: false, ct) is null)
            throw new CatalogApiException(422, "unknown_target");
        foreach (var (reference, expected) in ProposalPayloads.TypedReferences(payload))
        {
            if (reference.Id is not { } id) continue;
            var status = await CatalogRecordSql.LockAsync(db, expected, id, exclusive: false, ct)
                ?? throw new CatalogApiException(422, "unknown_catalog_reference");
            if (status != CatalogStatus.Verified) throw new CatalogApiException(422, "reference_not_verified");
        }
        switch (payload)
        {
            case MerchandisePayload merchandise:
                var category = await db.MerchandiseCategories.AsNoTracking().Where(row => row.Id == merchandise.CategoryId)
                    .Select(row => (CatalogStatus?)row.Status).SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(422, "unknown_category");
                if (category != CatalogStatus.Verified) throw new CatalogApiException(422, "reference_not_verified");
                break;
            case FormatPayload { Product.Id: { } productId, SupersedesFormatId: { } supersedes }:
                if (!await db.ProductFormats.AnyAsync(row => row.Id == supersedes && row.ProductId == productId, ct))
                    throw new CatalogApiException(422, "format_product_mismatch");
                break;
            case FormatPayload { SupersedesFormatId: not null }:
                throw new CatalogApiException(422, "format_product_mismatch");
            case IdentifierPayload { Product.Id: { } identifierProduct, Format.Id: { } identifierFormat }:
                if (!await db.ProductFormats.AnyAsync(row => row.Id == identifierFormat && row.ProductId == identifierProduct, ct))
                    throw new CatalogApiException(422, "format_product_mismatch");
                break;
            case NutritionPayload { Product.Id: { } nutritionProduct, Format.Id: { } nutritionFormat }:
                if (!await db.ProductFormats.AnyAsync(row => row.Id == nutritionFormat && row.ProductId == nutritionProduct, ct))
                    throw new CatalogApiException(422, "format_product_mismatch");
                break;
            case AliasPayload alias:
                // A suspended chain or store takes no new aliases until a curator reinstates it.
                if (!await db.RetailChains.AnyAsync(row => row.Id == alias.ChainId && row.Status == CatalogStatus.Verified, ct))
                    throw new CatalogApiException(422, "unknown_retail_chain");
                if (alias.StoreId is { } storeId && !await db.Stores.AnyAsync(row => row.Id == storeId && row.ChainId == alias.ChainId && row.IsVerified, ct))
                    throw new CatalogApiException(422, "store_chain_mismatch");
                if (alias is { Product.Id: { } aliasProduct, Format.Id: { } aliasFormat } &&
                    !await db.ProductFormats.AnyAsync(row => row.Id == aliasFormat && row.ProductId == aliasProduct, ct))
                    throw new CatalogApiException(422, "format_product_mismatch");
                break;
        }
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------

    private Task LockBundleAsync(Guid id, CancellationToken ct)
        => db.Database.ExecuteSqlAsync($"""
            SELECT 1 FROM personal.catalog_proposal_bundles WHERE id = {id} AND workspace_id = {writer.Workspace} FOR UPDATE
            """, ct);

    private async Task<ProposalBundleView> ViewAsync(CatalogProposalBundle bundle, CancellationToken ct)
        => ToView(bundle, await db.CatalogProposals.AsNoTracking().Where(row => row.BundleId == bundle.Id).ToArrayAsync(ct));

    private static int Limit(int? limit) => limit switch
    {
        null => 50,
        >= 1 and <= 100 => limit.Value,
        _ => throw new CatalogApiException(422, "invalid_limit")
    };

    internal static ProposalBundleView ToView(CatalogProposalBundle bundle, CatalogProposal[] proposals,
        IReadOnlyDictionary<Guid, Guid>? evidenceReceipts = null)
        => new(bundle.Id, bundle.Status.ToString(), bundle.Version, bundle.CreatedAt, bundle.SubmittedAt, bundle.DecidedAt,
            bundle.DecisionReason, proposals.OrderBy(row => ProposalPayloads.Rank(row.TargetType)).ThenBy(row => row.LocalKey, StringComparer.Ordinal)
                .Select(row => new ProposalItemView(row.Id, row.LocalKey, row.TargetType.ToString(), row.Status.ToString(), row.DependsOn,
                    JsonSerializer.Deserialize<JsonElement>(row.PayloadJson), row.TargetCanonicalId, row.ExpectedGlobalVersion,
                    row.ApprovedCanonicalId, row.ApprovedCanonicalVersion, row.ApprovedAsReuse, row.EvidenceKind, row.EvidenceId,
                    row.Reason, row.EvidenceId is { } line && evidenceReceipts?.TryGetValue(line, out var receipt) == true ? receipt : (Guid?)null))
                .ToArray());
}

/// <summary>Locks the current authorization rows of a workspace (FOR SHARE until the transaction ends).</summary>
internal static class AuthorizationLocks
{
    public static async Task<Dictionary<ContributionType, AuthorizationRow>> ShareAsync(BasketDbContext db, Guid workspaceId,
        bool catalog, bool alias, bool nutrition, CancellationToken ct)
    {
        var types = new List<string>();
        if (catalog) types.Add(nameof(ContributionType.Catalog));
        if (alias) types.Add(nameof(ContributionType.Alias));
        if (nutrition) types.Add(nameof(ContributionType.Nutrition));
        var typeNames = types.ToArray();
        var rows = await db.Database.SqlQuery<AuthorizationRow>($"""
            SELECT id AS "Id", type AS "Type", version AS "Version", is_authorized AS "IsAuthorized"
            FROM personal.contribution_authorizations
            WHERE workspace_id = {workspaceId} AND scope_id IS NULL AND is_current AND type = ANY({typeNames})
            ORDER BY type FOR SHARE
            """).ToListAsync(ct);
        return rows.ToDictionary(row => Enum.Parse<ContributionType>(row.Type));
    }
}

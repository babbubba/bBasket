using System.Globalization;
using System.Text.Json;
using bBasket.Api.Market;
using bBasket.Api.Security;
using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace bBasket.Api.Catalog;

/// <summary>
/// The curator's side: a sanitized queue (no workspace, actor, evidence, source link or exact time), atomic bundle
/// approval that creates Verified global records or reuses canonical ones, rejection and conflict reports, review items
/// for suspended records, and the contextual propose-and-approve flow.
/// Approval lock order, shared with submit and revocation: curator grant, proposing workspace's current authorization
/// rows (FOR SHARE), bundle row (FOR UPDATE), reused/changed global rows, then the inserts. A revocation that commits
/// first makes the approval fail with 409 authorization_revoked before anything is published.
/// </summary>
internal sealed class ProposalReview(BasketDbContext db, CatalogWriter curator, ProposalService proposals, RequestActor actor,
    PriceProjection prices, TimeProvider clock)
{
    // ---- Sanitized queue ---------------------------------------------------------------------------------------

    public async Task<ReviewBundleSummary[]> QueueAsync(int? limit, CancellationToken ct)
    {
        var take = limit switch { null => 50, >= 1 and <= 100 => limit.Value, _ => throw new CatalogApiException(422, "invalid_limit") };
        var bundles = await db.CatalogProposalBundles.IgnoreQueryFilters().AsNoTracking().Where(row => row.Status == ProposalStatus.Submitted)
            .OrderBy(row => row.SubmittedAt).ThenBy(row => row.Id).Take(take).Select(row => new { row.Id, row.Version, row.SubmittedAt }).ToArrayAsync(ct);
        var ids = bundles.Select(row => row.Id).ToArray();
        var items = (await db.CatalogProposals.IgnoreQueryFilters().AsNoTracking().Where(row => ids.Contains(row.BundleId))
            .Select(row => new { row.BundleId, row.TargetType }).ToArrayAsync(ct)).ToLookup(row => row.BundleId);
        return bundles.Select(row => new ReviewBundleSummary(row.Id, row.Version, DateOnly.FromDateTime((row.SubmittedAt ?? default).UtcDateTime),
            items[row.Id].Count(), items[row.Id].Select(item => item.TargetType.ToString()).Distinct().Order().ToArray())).ToArray();
    }

    public async Task<ReviewBundleView?> GetAsync(Guid id, CancellationToken ct)
    {
        var bundle = await db.CatalogProposalBundles.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == id && row.Status == ProposalStatus.Submitted, ct);
        if (bundle is null) return null;
        // Only allowlisted columns are read: the evidence pointer, workspace and actor never leave the database here.
        var rows = await db.CatalogProposals.IgnoreQueryFilters().AsNoTracking().Where(row => row.BundleId == id)
            .Select(row => new { row.LocalKey, row.TargetType, row.PayloadJson, row.DependsOn, row.TargetCanonicalId, row.ExpectedGlobalVersion })
            .ToArrayAsync(ct);
        // A store shows which legal entity operates it: one proposed in the bundle (by key) or an existing record (by id).
        var payloads = rows.ToDictionary(row => row.LocalKey, row => ProposalPayloads.Deserialize(row.TargetType, row.PayloadJson), StringComparer.Ordinal);
        var legalEntities = payloads.Where(entry => entry.Value is LegalEntityPayload)
            .ToDictionary(entry => "key:" + entry.Key, entry => Label((LegalEntityPayload)entry.Value), StringComparer.Ordinal);
        var legalIds = payloads.Values.OfType<StorePayload>().Select(store => store.LegalEntity?.Id).OfType<Guid>().Distinct().ToArray();
        foreach (var legal in await db.RetailerLegalEntities.AsNoTracking().Where(row => legalIds.Contains(row.Id))
                     .Select(row => new { row.Id, row.LegalName, row.Country, row.VatNumber }).ToArrayAsync(ct))
            legalEntities["id:" + legal.Id] = Label(new LegalEntityPayload(legal.LegalName, "", legal.Country, legal.VatNumber));
        return new ReviewBundleView(bundle.Id, bundle.Version, DateOnly.FromDateTime((bundle.SubmittedAt ?? default).UtcDateTime),
            rows.OrderBy(row => ProposalPayloads.Rank(row.TargetType)).ThenBy(row => row.LocalKey, StringComparer.Ordinal)
                .Select(row => new ReviewItemView(row.LocalKey, row.TargetType.ToString(),
                    Describe(ProposalPayloads.Deserialize(row.TargetType, row.PayloadJson), legalEntities), row.DependsOn,
                    JsonSerializer.Deserialize<JsonElement>(row.PayloadJson), row.TargetCanonicalId, row.ExpectedGlobalVersion)).ToArray());
    }

    // ---- Decisions ---------------------------------------------------------------------------------------------

    public Task<BundleApprovalView> ApproveAsync(Guid bundleId, BundleApproveInput input, CancellationToken ct)
    {
        if (input.ExpectedVersion is null) throw new CatalogApiException(422, "expected_version_required");
        curator.AuditSource = "approval";
        return curator.WriteAsync(async () =>
        {
            await prices.LockCatalogGateAsync(exclusive: true, ct);
            return await ApproveCoreAsync(bundleId, input.ExpectedVersion, input.Mappings, contextual: false, ct);
        }, ct);
    }

    public Task<BundleDecisionView> RejectAsync(Guid bundleId, BundleDecisionInput input, CancellationToken ct)
        => DecideAsync(bundleId, input, ProposalStatus.Rejected, "BundleRejected", ct);

    public Task<BundleDecisionView> ConflictAsync(Guid bundleId, BundleDecisionInput input, CancellationToken ct)
        => DecideAsync(bundleId, input, ProposalStatus.Conflicting, "BundleMarkedConflicting", ct);

    /// <summary>
    /// A curator working in their own workspace proposes and approves in one request. Two distinct audited actions
    /// (submission, then approval) run in one transaction; the workspace authorization is checked exactly as for anyone.
    /// </summary>
    public async Task<BundleApprovalView> ProposeAndApproveAsync(ContextualApproveInput input, CancellationToken ct)
    {
        await using var own = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await prices.LockCatalogGateAsync(exclusive: true, ct);
        var correlation = curator.CorrelationId;
        var (created, _) = await proposals.CreateAsync(new ProposalBundleInput(input.Items), ct);
        var submitted = await proposals.SubmitAsync(created.Id, null, ct);
        CatalogAudit.Record(db, "ProposalBundle", submitted.Id, "BundleSubmittedByCurator", actor.UserId, correlation,
            new { items = submitted.Items.Length, contextual = true });
        curator.AuditSource = "approval";
        var approved = await curator.WriteAsync(() => ApproveCoreAsync(submitted.Id, null, input.Mappings, contextual: true, ct), ct);
        if (own is not null) await own.CommitAsync(ct);
        return approved;
    }

    private async Task<BundleApprovalView> ApproveCoreAsync(Guid bundleId, long? expectedVersion, ReviewMappingInput[]? mappings,
        bool contextual, CancellationToken ct)
    {
        var head = await db.CatalogProposalBundles.IgnoreQueryFilters().AsNoTracking().Where(row => row.Id == bundleId)
            .Select(row => new { row.WorkspaceId, row.RequiresCatalog, row.RequiresAlias, row.RequiresNutrition }).SingleOrDefaultAsync(ct)
            ?? throw new CatalogApiException(404, "not_found");
        using var writeScope = db.AllowWritesToWorkspace(head.WorkspaceId);

        var authorizations = await AuthorizationLocks.ShareAsync(db, head.WorkspaceId, head.RequiresCatalog, head.RequiresAlias, head.RequiresNutrition, ct);
        await LockBundleAsync(bundleId, ct);
        var bundle = await db.CatalogProposalBundles.IgnoreQueryFilters().SingleAsync(row => row.Id == bundleId, ct);
        var items = (await db.CatalogProposals.IgnoreQueryFilters().Where(row => row.BundleId == bundleId).ToArrayAsync(ct))
            .OrderBy(row => ProposalPayloads.Rank(row.TargetType)).ThenBy(row => row.LocalKey, StringComparer.Ordinal).ToArray();

        // Approving an approved bundle again returns the same mapping (retry-safe), whatever happened afterwards.
        if (bundle.Status == ProposalStatus.Approved) return MappingView(bundle, items);
        if (bundle.Status != ProposalStatus.Submitted) throw new CatalogApiException(409, "bundle_not_submitted");
        if (expectedVersion is { } expected && expected != bundle.Version) throw new CatalogApiException(412, "stale_version");

        // The decisive check: the workspace's authorization as committed now, held until this transaction ends.
        authorizations.TryGetValue(ContributionType.Catalog, out var catalog);
        authorizations.TryGetValue(ContributionType.Alias, out var alias);
        authorizations.TryGetValue(ContributionType.Nutrition, out var nutritionAuthorization);
        if ((bundle.RequiresCatalog && catalog is not { IsAuthorized: true }) || (bundle.RequiresAlias && alias is not { IsAuthorized: true }) ||
            (bundle.RequiresNutrition && nutritionAuthorization is not { IsAuthorized: true }))
            throw new CatalogApiException(409, "authorization_revoked");

        var reuse = ReadMappings(mappings, items);
        // Retailer keys (chain names, VAT, store codes and addresses) are unique by convention, not by constraint: writers take turns.
        if (items.Any(item => CatalogRecordSql.IsRetailer(item.TargetType))) await curator.LockAsync(RetailerApproval.LockKey, ct);
        var now = clock.GetUtcNow();
        var canonical = new Dictionary<string, (Guid Id, long Version, bool Reused)>(StringComparer.Ordinal);
        var createdFormats = new Dictionary<Guid, ProductFormat>();
        var formatCounters = new Dictionary<Guid, int>();
        var createdCount = 0;

        foreach (var item in items)
        {
            var payload = ProposalPayloads.Deserialize(item.TargetType, item.PayloadJson);
            await ProposalService.ValidateGlobalReferencesAsync(db, payload, item.TargetCanonicalId, item.TargetType, ct);

            Guid? Resolve(PayloadRef? reference) => reference is null ? null : reference.Id ?? canonical[reference.Key!].Id;
            // Reuse: the curator's explicit choice, else the target the proposer pointed at.
            reuse.TryGetValue(item.LocalKey, out var choice);
            // A nutrition profile is always a new version of its series: there is no canonical profile to point at instead.
            if (item.TargetType == ProposalTargetType.NutritionProfile && choice is not null) throw new CatalogApiException(422, "invalid_mapping");
            if (item.TargetCanonicalId is { } target && choice?.ReuseCanonicalId is { } other && other != target)
                throw new CatalogApiException(422, "mapping_conflict");
            var reuseId = choice?.ReuseCanonicalId ?? item.TargetCanonicalId;
            // Retailer records are never duplicated: the same normalized keys mean the same global record (link, not create).
            if (reuseId is null && CatalogRecordSql.IsRetailer(item.TargetType)) reuseId = await RetailerApproval.FindExistingAsync(db, item.LocalKey, payload, Resolve, ct);
            if (reuseId is { } existingId)
            {
                var status = await CatalogRecordSql.LockAsync(db, item.TargetType, existingId, exclusive: false, ct)
                    ?? throw new CatalogApiException(422, "unknown_catalog_reference");
                if (status != CatalogStatus.Verified) throw new CatalogApiException(422, "reference_not_verified");
                var version = await CatalogRecordSql.VersionAsync(db, item.TargetType, existingId, ct);
                var expectedGlobal = choice?.ExpectedGlobalVersion ?? (item.TargetCanonicalId == existingId ? item.ExpectedGlobalVersion : null);
                if (expectedGlobal is { } seen && seen != version) throw new CatalogApiException(412, "stale_global_version");
                canonical[item.LocalKey] = (existingId, version, true);
                continue;
            }

            var id = Guid.NewGuid();
            switch (payload)
            {
                case BrandPayload brand:
                    db.Brands.Add(new Brand
                    {
                        Id = id, Name = brand.Name, NormalizedName = brand.NormalizedName, Country = brand.Country,
                        Aliases = brand.Aliases, Status = CatalogStatus.Verified
                    });
                    break;
                case MerchandisePayload merchandise:
                    db.MerchandiseProducts.Add(new MerchandiseProduct
                    {
                        Id = id, CategoryId = merchandise.CategoryId, CanonicalName = merchandise.CanonicalName,
                        NormalizedName = merchandise.NormalizedName, Synonyms = merchandise.Synonyms,
                        PreferredComparisonBasis = Enum.Parse<ComparisonBasis>(merchandise.Basis), Status = CatalogStatus.Verified
                    });
                    break;
                case ProductPayload product:
                    db.CommercialProducts.Add(new CommercialProduct
                    {
                        Id = id, CanonicalName = product.CanonicalName, NormalizedName = product.NormalizedName,
                        BrandId = Resolve(product.Brand), MerchandiseProductId = Resolve(product.Merchandise),
                        Variant = product.Variant, Status = CatalogStatus.Verified
                    });
                    break;
                case FormatPayload format:
                    var productId = Resolve(format.Product)!.Value;
                    var validFrom = format.ValidFrom ?? DateOnly.FromDateTime(now.UtcDateTime);
                    // The product row lock serializes version numbering and the closing of a superseded format.
                    if (format.Product.Id is not null || canonical[format.Product.Key!].Reused)
                    {
                        await CatalogRecordSql.LockAsync(db, ProposalTargetType.CommercialProduct, productId, exclusive: true, ct);
                        if (!formatCounters.ContainsKey(productId))
                            formatCounters[productId] = await db.ProductFormats.Where(row => row.ProductId == productId)
                                .MaxAsync(row => (int?)row.Version, ct) ?? 0;
                    }
                    else formatCounters.TryAdd(productId, 0);
                    formatCounters[productId]++;
                    var created = new ProductFormat
                    {
                        Id = id, ProductId = productId, Version = formatCounters[productId], NetQuantity = format.NetQuantity,
                        NetUnit = format.NetUnit, DrainedQuantity = format.DrainedQuantity, DrainedUnit = format.DrainedUnit,
                        PackCount = format.PackCount, QuantityPerPiece = format.QuantityPerPiece, SaleUnit = format.SaleUnit,
                        ValidFrom = validFrom, Status = CatalogStatus.Verified
                    };
                    if (format.SupersedesFormatId is { } supersedes)
                    {
                        var previous = await db.ProductFormats.SingleOrDefaultAsync(row => row.Id == supersedes && row.ProductId == productId, ct)
                            ?? throw new CatalogApiException(422, "format_product_mismatch");
                        if (previous.ValidTo is not null || previous.ValidFrom >= validFrom)
                            throw new CatalogApiException(422, "format_not_supersedable");
                        previous.ValidTo = validFrom;
                    }
                    createdFormats[id] = created;
                    db.ProductFormats.Add(created);
                    if (format.SupersedesFormatId is { } closed)
                        await FormatSupersession.ApplyAsync(db, productId, closed, validFrom, head.WorkspaceId, curator.SaveAsync, ct);
                    break;
                case IdentifierPayload identifier:
                    db.ProductIdentifiers.Add(new ProductIdentifier
                    {
                        Id = id, ProductId = Resolve(identifier.Product)!.Value, FormatId = Resolve(identifier.Format), Gtin = identifier.Gtin,
                        Status = CatalogStatus.Verified, ValidFrom = identifier.ValidFrom ?? DateOnly.FromDateTime(now.UtcDateTime),
                        ValidTo = identifier.ValidTo
                    });
                    break;
                case ChainPayload chain:
                    db.RetailChains.Add(new RetailChain
                    {
                        Id = id, CanonicalName = chain.Name, NormalizedName = chain.NormalizedName, Country = chain.Country, Aliases = chain.Aliases,
                        Status = CatalogStatus.Verified
                    });
                    break;
                case LegalEntityPayload legal:
                    db.RetailerLegalEntities.Add(new RetailerLegalEntity
                    {
                        Id = id, LegalName = legal.LegalName, NormalizedName = legal.NormalizedName, Country = legal.Country, VatNumber = legal.VatNumber,
                        Status = CatalogStatus.Verified
                    });
                    break;
                case StorePayload store:
                    var storeChain = Resolve(store.Chain)!.Value;
                    var chainCountry = db.RetailChains.Local.FirstOrDefault(row => row.Id == storeChain)?.Country
                        ?? await db.RetailChains.AsNoTracking().Where(row => row.Id == storeChain).Select(row => row.Country).SingleAsync(ct);
                    // The same rule as the curator paths: a store's legal entity operates in the store's country.
                    if (Resolve(store.LegalEntity) is { } storeLegal)
                    {
                        var legalCountry = db.RetailerLegalEntities.Local.FirstOrDefault(row => row.Id == storeLegal)?.Country
                            ?? await db.RetailerLegalEntities.AsNoTracking().Where(row => row.Id == storeLegal).Select(row => row.Country).SingleAsync(ct);
                        if (legalCountry != (store.Country ?? chainCountry)) throw new CatalogApiException(422, "legal_entity_country_mismatch",
                            new Dictionary<string, object?> { ["key"] = item.LocalKey });
                    }
                    var createdStore = new Store
                    {
                        Id = id, ChainId = storeChain, LegalEntityId = Resolve(store.LegalEntity), VerifiedStoreCode = store.StoreCode, City = store.City,
                        PostalCode = store.PostalCode, Country = store.Country ?? chainCountry, TimeZone = store.TimeZone, Status = CatalogStatus.Verified
                    };
                    createdStore.SetAddress(store.Address);
                    db.Stores.Add(createdStore);
                    break;
                case NutritionPayload nutrition:
                    await NutritionApproval.CreateAsync(db, id, nutrition, DateOnly.FromDateTime(now.UtcDateTime), curator.SaveAsync, ct);
                    break;
                case AliasPayload aliasPayload:
                    var aliasFormat = Resolve(aliasPayload.Format);
                    if (aliasFormat is { } formatId)
                    {
                        var pack = createdFormats.TryGetValue(formatId, out var fresh)
                            ? new PackShape(fresh.NetQuantity, fresh.NetUnit, fresh.DrainedQuantity, fresh.DrainedUnit, fresh.PackCount, fresh.QuantityPerPiece)
                            : await db.ProductFormats.AsNoTracking().Where(row => row.Id == formatId).Select(row => new PackShape(
                                row.NetQuantity, row.NetUnit, row.DrainedQuantity, row.DrainedUnit, row.PackCount, row.QuantityPerPiece))
                                .SingleAsync(ct);
                        if (PrintedFormatParser.Compare(PrintedFormatParser.Parse(aliasPayload.NormalizedText), pack) == PrintedFormatMatch.Conflicts)
                            throw new CatalogApiException(422, "format_evidence_conflict");
                    }
                    db.GlobalReceiptAliases.Add(new GlobalReceiptAlias
                    {
                        Id = id, ChainId = aliasPayload.ChainId, StoreId = aliasPayload.StoreId, PrintedCode = aliasPayload.PrintedCode,
                        RawExample = aliasPayload.RawExample, NormalizedText = aliasPayload.NormalizedText,
                        NormalizerVersion = AliasNormalizer.Version, ProductId = Resolve(aliasPayload.Product)!.Value, FormatId = aliasFormat,
                        Status = CatalogStatus.Verified, ValidFrom = aliasPayload.ValidFrom ?? DateOnly.FromDateTime(now.UtcDateTime),
                        ValidTo = aliasPayload.ValidTo
                    });
                    break;
            }
            db.CatalogRecordMetas.Add(new CatalogRecordMeta
            {
                EntityType = item.TargetType, EntityId = id, Origin = CatalogOrigin.Contribution,
                Version = 1, UpdatedAt = now
            });
            canonical[item.LocalKey] = (id, 1, false);
            createdCount++;
        }

        foreach (var item in items)
        {
            var (id, version, reused) = canonical[item.LocalKey];
            var required = item.TargetType.RequiredAuthorization() switch
            {
                ContributionType.Alias => alias!,
                ContributionType.Nutrition => nutritionAuthorization!,
                _ => catalog!
            };
            item.Status = ProposalStatus.Approved;
            item.ApprovedCanonicalId = id;
            item.ApprovedCanonicalVersion = version;
            item.ApprovedAsReuse = reused;
            item.UpdatedAt = now;
            db.CatalogContributionSources.Add(new CatalogContributionSource
            {
                Id = Guid.NewGuid(), WorkspaceId = head.WorkspaceId, ProposalId = item.Id, BundleId = bundleId, CanonicalType = item.TargetType,
                CanonicalId = id, CanonicalVersion = version, AuthorizationId = required.Id, AuthorizationVersion = required.Version,
                Status = ContributionSourceStatus.Active, IsReuse = reused, EvidenceKind = item.EvidenceKind, EvidenceId = item.EvidenceId,
                CreatedAt = now
            });
        }
        bundle.Status = ProposalStatus.Approved;
        bundle.Version++;
        bundle.DecidedAt = now;
        bundle.DecidedByUserId = actor.UserId;
        CatalogAudit.Record(db, "ProposalBundle", bundleId, "BundleApproved", actor.UserId, curator.CorrelationId,
            new { items = items.Length, created = createdCount, reused = items.Length - createdCount, contextual });
        // Saved while the write scope of the proposing workspace is still open. The approval is committed to the proposals first so
        // the open drafts of that workspace can be linked to exactly the proposals just approved (nothing in other workspaces).
        await curator.SaveAsync(ct);
        await CatalogLinking.AutoLinkAsync(db, head.WorkspaceId, bundleId, actor.UserId, now, ct);
        await curator.SaveAsync(ct);
        return MappingView(bundle, items);
    }

    private async Task<BundleDecisionView> DecideAsync(Guid bundleId, BundleDecisionInput input, ProposalStatus outcome, string action,
        CancellationToken ct)
    {
        if (input.ExpectedVersion is null) throw new CatalogApiException(422, "expected_version_required");
        var reason = RetailerText.Required(input.Reason, 500);
        return await curator.WriteAsync(async () =>
        {
            var head = await db.CatalogProposalBundles.IgnoreQueryFilters().AsNoTracking().Where(row => row.Id == bundleId)
                .Select(row => new { row.WorkspaceId }).SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(404, "not_found");
            using var writeScope = db.AllowWritesToWorkspace(head.WorkspaceId);
            await LockBundleAsync(bundleId, ct);
            var bundle = await db.CatalogProposalBundles.IgnoreQueryFilters().SingleAsync(row => row.Id == bundleId, ct);
            if (bundle.Status == outcome) return new BundleDecisionView(bundle.Id, bundle.Status.ToString(), bundle.Version);
            if (bundle.Status != ProposalStatus.Submitted) throw new CatalogApiException(409, "bundle_not_submitted");
            if (input.ExpectedVersion != bundle.Version) throw new CatalogApiException(412, "stale_version");
            var now = clock.GetUtcNow();
            bundle.Status = outcome;
            bundle.Version++;
            bundle.DecidedAt = now;
            bundle.DecidedByUserId = actor.UserId;
            bundle.DecisionReason = reason;
            foreach (var proposal in await db.CatalogProposals.IgnoreQueryFilters().Where(row => row.BundleId == bundleId).ToArrayAsync(ct))
            {
                proposal.Status = outcome;
                proposal.Reason = reason;
                proposal.UpdatedAt = now;
            }
            // Nothing in the global catalog is touched: a rejection or conflict report never overwrites a record.
            CatalogAudit.Record(db, "ProposalBundle", bundleId, action, actor.UserId, curator.CorrelationId, new { outcome = outcome.ToString() });
            await curator.SaveAsync(ct);
            return new BundleDecisionView(bundle.Id, bundle.Status.ToString(), bundle.Version);
        }, ct);
    }

    // ---- Review items (records parked after a revocation) --------------------------------------------------------

    public async Task<CatalogReviewItemView[]> ReviewItemsAsync(bool includeResolved, int? limit, CancellationToken ct)
    {
        var take = limit switch { null => 50, >= 1 and <= 100 => limit.Value, _ => throw new CatalogApiException(422, "invalid_limit") };
        var rows = db.CatalogReviewItems.AsNoTracking().Where(row => includeResolved || row.Status == ReviewItemStatus.Open);
        var items = await rows.OrderBy(row => row.CreatedAt).ThenBy(row => row.Id).Take(take).ToArrayAsync(ct);
        var labels = await RecordLabelsAsync(items, ct);
        var views = new List<CatalogReviewItemView>();
        foreach (var item in items)
        {
            var status = await CatalogRecordSql.StatusAsync(db, item.EntityType, item.EntityId, ct);
            views.Add(new CatalogReviewItemView(item.Id, item.EntityType.ToString(), item.EntityId, item.Reason, item.Status.ToString(), status,
                DateOnly.FromDateTime(item.CreatedAt.UtcDateTime), labels.GetValueOrDefault((item.EntityType, item.EntityId))));
        }
        return views.ToArray();
    }

    /// <summary>
    /// Display labels of the records behind review items, read whatever their status (a parked record is usually not Verified, so
    /// the public reads cannot name it). One query per record type; global catalog records only.
    /// </summary>
    private async Task<Dictionary<(ProposalTargetType Type, Guid Id), string>> RecordLabelsAsync(IReadOnlyCollection<CatalogReviewItem> items,
        CancellationToken ct)
    {
        Guid[] Ids(ProposalTargetType type) => items.Where(item => item.EntityType == type).Select(item => item.EntityId).Distinct().ToArray();
        var labels = new Dictionary<(ProposalTargetType Type, Guid Id), string>();
        void Add(ProposalTargetType type, Guid id, params string?[] parts)
        {
            var label = Label(parts);
            if (label.Length > 0) labels[(type, id)] = label;
        }

        if (Ids(ProposalTargetType.CommercialProduct) is { Length: > 0 } products)
            foreach (var row in await (from product in db.CommercialProducts.AsNoTracking().Where(row => products.Contains(row.Id))
                                       join b in db.Brands.AsNoTracking() on product.BrandId equals b.Id into brands
                                       from brand in brands.DefaultIfEmpty()
                                       select new { product.Id, product.CanonicalName, product.Variant, Brand = brand == null ? null : brand.Name })
                         .ToArrayAsync(ct))
                Add(ProposalTargetType.CommercialProduct, row.Id, row.CanonicalName, row.Variant, row.Brand);
        if (Ids(ProposalTargetType.Brand) is { Length: > 0 } brandIds)
            foreach (var row in await db.Brands.AsNoTracking().Where(row => brandIds.Contains(row.Id)).Select(row => new { row.Id, row.Name }).ToArrayAsync(ct))
                Add(ProposalTargetType.Brand, row.Id, row.Name);
        if (Ids(ProposalTargetType.RetailChain) is { Length: > 0 } chains)
            foreach (var row in await db.RetailChains.AsNoTracking().Where(row => chains.Contains(row.Id))
                         .Select(row => new { row.Id, row.CanonicalName, row.Country }).ToArrayAsync(ct))
                Add(ProposalTargetType.RetailChain, row.Id, $"{row.CanonicalName} ({row.Country})");
        if (Ids(ProposalTargetType.RetailerLegalEntity) is { Length: > 0 } legals)
            foreach (var row in await db.RetailerLegalEntities.AsNoTracking().Where(row => legals.Contains(row.Id))
                         .Select(row => new { row.Id, row.LegalName, row.Country }).ToArrayAsync(ct))
                Add(ProposalTargetType.RetailerLegalEntity, row.Id, $"{row.LegalName} ({row.Country})");
        if (Ids(ProposalTargetType.Store) is { Length: > 0 } stores)
            foreach (var row in await (from store in db.Stores.AsNoTracking().Where(row => stores.Contains(row.Id))
                                       join chain in db.RetailChains.AsNoTracking() on store.ChainId equals chain.Id
                                       select new { store.Id, Chain = chain.CanonicalName, store.Address, store.PostalCode, store.City, store.VerifiedStoreCode })
                         .ToArrayAsync(ct))
                Add(ProposalTargetType.Store, row.Id, row.Chain, StorePlace(row.Address, row.PostalCode, row.City, row.VerifiedStoreCode));
        return labels;
    }

    private static string Label(string?[] parts, string separator = " · ")
        => string.Join(separator, parts.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part!.Trim()));

    /// <summary>Reinstate (the curator vouches for the record: it becomes curator-origin and Verified again) or Deprecate.</summary>
    public Task<CatalogReviewItemView> ResolveReviewItemAsync(Guid id, ReviewResolveInput input, CancellationToken ct)
    {
        if (input.Resolution is not ("Reinstate" or "Deprecate")) throw new CatalogApiException(422, "invalid_resolution");
        return curator.WriteAsync(async () =>
        {
            await prices.LockCatalogGateAsync(exclusive: true, ct);
            var item = await db.CatalogReviewItems.SingleOrDefaultAsync(row => row.Id == id, ct) ?? throw new CatalogApiException(404, "not_found");
            if (item.Status == ReviewItemStatus.Resolved) return await ViewAsync(item, ct);
            var current = await CatalogRecordSql.LockAsync(db, item.EntityType, item.EntityId, exclusive: true, ct);
            if (item.Reason == RetailerKeyBackfill.CollisionReason && current == CatalogStatus.Verified)
            {
                // A key collision found by the backfill never suspended anything: Reinstate keeps the record as it is (acknowledged),
                // Deprecate retires this duplicate. The curator can also edit the store or map later proposals first.
                if (input.Resolution == "Deprecate")
                {
                    await CatalogRecordSql.SetStatusAsync(db, item.EntityType, item.EntityId, CatalogStatus.Verified, CatalogStatus.Deprecated, ct);
                    await CatalogRecordSql.BumpVersionAsync(db, item.EntityType, item.EntityId, null, ct);
                    await prices.IdentityChangedAsync(item.EntityType, item.EntityId, ct);
                }
                item.Status = ReviewItemStatus.Resolved;
                item.ResolvedAt = clock.GetUtcNow();
                item.Resolution = input.Resolution;
                CatalogAudit.Record(db, item.EntityType.ToString(), item.EntityId, input.Resolution == "Deprecate" ? "DeprecatedByCurator" : "CollisionAcknowledged",
                    actor.UserId, curator.CorrelationId, new { reason = item.Reason });
                return await ViewAsync(item, ct);
            }
            if (item.Reason == RetailerKeyBackfill.CollisionReason && current == CatalogStatus.Deprecated)
            {
                // The record was retired another way (for example through another review item): the collision is moot. Either answer
                // closes the item without changing the record, so it never stays open and unresolvable.
                item.Status = ReviewItemStatus.Resolved;
                item.ResolvedAt = clock.GetUtcNow();
                item.Resolution = input.Resolution;
                CatalogAudit.Record(db, item.EntityType.ToString(), item.EntityId, "CollisionClosed", actor.UserId, curator.CorrelationId,
                    new { reason = item.Reason, status = current.ToString() });
                return await ViewAsync(item, ct);
            }
            if (current != CatalogStatus.Conflicting) throw new CatalogApiException(409, "record_state_changed");
            var target = input.Resolution == "Reinstate" ? CatalogStatus.Verified : CatalogStatus.Deprecated;
            try
            {
                await CatalogRecordSql.SetStatusAsync(db, item.EntityType, item.EntityId, CatalogStatus.Conflicting, target, ct);
            }
            catch (PostgresException exception) when (exception.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ExclusionViolation)
            {
                throw new CatalogApiException(409, "catalog_conflict");
            }
            await CatalogRecordSql.BumpVersionAsync(db, item.EntityType, item.EntityId, target == CatalogStatus.Verified ? CatalogOrigin.Curator : null, ct);
            // Reinstated identities re-verify (and republish) the price sources that point at them; deprecated ones stay withdrawn.
            await prices.IdentityChangedAsync(item.EntityType, item.EntityId, ct);
            item.Status = ReviewItemStatus.Resolved;
            item.ResolvedAt = clock.GetUtcNow();
            item.Resolution = input.Resolution;
            CatalogAudit.Record(db, item.EntityType.ToString(), item.EntityId, input.Resolution == "Reinstate" ? "ReinstatedByCurator" : "DeprecatedByCurator",
                actor.UserId, curator.CorrelationId, new { reason = item.Reason, status = target.ToString() });
            return await ViewAsync(item, ct);
        }, ct);
    }

    private async Task<CatalogReviewItemView> ViewAsync(CatalogReviewItem item, CancellationToken ct)
    {
        var status = await CatalogRecordSql.StatusAsync(db, item.EntityType, item.EntityId, ct);
        var labels = await RecordLabelsAsync([item], ct);
        return new CatalogReviewItemView(item.Id, item.EntityType.ToString(), item.EntityId, item.Reason, item.Status.ToString(), status,
            DateOnly.FromDateTime(item.CreatedAt.UtcDateTime), labels.GetValueOrDefault((item.EntityType, item.EntityId)));
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------

    private Task LockBundleAsync(Guid id, CancellationToken ct)
        => db.Database.ExecuteSqlAsync($"SELECT 1 FROM personal.catalog_proposal_bundles WHERE id = {id} FOR UPDATE", ct);

    private static Dictionary<string, ReviewMappingInput> ReadMappings(ReviewMappingInput[]? mappings, CatalogProposal[] items)
    {
        var result = new Dictionary<string, ReviewMappingInput>(StringComparer.Ordinal);
        foreach (var mapping in mappings ?? [])
        {
            if (mapping.Key is null || items.All(item => item.LocalKey != mapping.Key) || mapping.ReuseCanonicalId is null && mapping.ExpectedGlobalVersion is null ||
                mapping.ExpectedGlobalVersion is <= 0 || !result.TryAdd(mapping.Key, mapping))
                throw new CatalogApiException(422, "invalid_mapping");
        }
        return result;
    }

    private static BundleApprovalView MappingView(CatalogProposalBundle bundle, CatalogProposal[] items)
        => new(bundle.Id, bundle.Status.ToString(), bundle.Version, items.Where(item => item.ApprovedCanonicalId is not null).Select(item =>
            new ApprovedMappingView(item.LocalKey, item.TargetType.ToString(), item.ApprovedCanonicalId!.Value,
                item.ApprovedCanonicalVersion!.Value, item.ApprovedAsReuse)).ToArray());

    /// <summary>Italian decimal comma, no grouping, no trailing zeros. Fixed format, never the thread culture (and no ICU needed).</summary>
    private static readonly NumberFormatInfo ItalianNumbers = new() { NumberDecimalSeparator = "," };

    /// <summary>A quantity in the curator texts: «0,5», «400», «1,25».</summary>
    internal static string Quantity(decimal value) => value.ToString("0.######", ItalianNumbers);

    private static string Label(LegalEntityPayload legal) => Label([$"{legal.LegalName} ({legal.Country})", legal.VatNumber is { } vat ? $"P. IVA {vat}" : null]);

    /// <summary>
    /// The one store format of the curator texts, as the client's <c>describeStore</c>: «address, postal code city (codice X)».
    /// Never invents a missing part; without an address the code stands alone.
    /// </summary>
    private static string StorePlace(string? address, string? postalCode, string? city, string? code)
    {
        var place = Label([address, Label([postalCode, city], " ")], ", ");
        return string.IsNullOrWhiteSpace(code) ? place : place.Length == 0 ? $"codice {code.Trim()}" : $"{place} (codice {code.Trim()})";
    }

    private static string LegalLabel(PayloadRef reference, IReadOnlyDictionary<string, string> legalEntities)
        => legalEntities.TryGetValue(reference.Id is { } id ? "id:" + id : "key:" + reference.Key, out var label) ? label
            : reference.Id is { } unknown ? $"società {unknown}" : $"società della voce {reference.Key}";

    /// <summary>
    /// Curator-facing one-liner in Italian. The client shows the item type label before it, so the text never repeats the type
    /// word (no «Marca …», «Prodotto …»): it starts with the record's own name or data.
    /// </summary>
    private static string Describe(object payload, IReadOnlyDictionary<string, string> legalEntities) => payload switch
    {
        BrandPayload brand => brand.Name + (brand.Country is null ? "" : $" ({brand.Country})"),
        MerchandisePayload merchandise => merchandise.CanonicalName,
        ProductPayload product => Label([product.CanonicalName, product.Variant]),
        FormatPayload format => Label(
        [
            format.NetQuantity is { } net ? $"netto {Quantity(net)} {format.NetUnit}" : null,
            format.DrainedQuantity is { } drained ? $"sgocciolato {Quantity(drained)} {format.DrainedUnit}" : null,
            format.PackCount is { } count ? $"{count.ToString(CultureInfo.InvariantCulture)} pezzi" : null,
            format.QuantityPerPiece is { } piece ? $"{Quantity(piece)} a pezzo" : null,
            $"unità di vendita {format.SaleUnit}"
        ], ", "),
        IdentifierPayload identifier => identifier.Gtin,
        NutritionPayload nutrition => NutritionApproval.Describe(nutrition),
        ChainPayload chain => Label([$"{chain.Name} ({chain.Country})", chain.Aliases.Length == 0 ? null : $"alias: {string.Join(", ", chain.Aliases)}"]),
        LegalEntityPayload legal => Label(legal),
        StorePayload store => Label(
        [
            StorePlace(store.Address, store.PostalCode, store.City, store.StoreCode) is { Length: > 0 } place ? place : "indirizzo non indicato",
            store.Country is null ? null : $"paese {store.Country}",
            store.LegalEntity is null ? null : $"gestito da {LegalLabel(store.LegalEntity, legalEntities)}"
        ]),
        AliasPayload alias => $"«{alias.RawExample}»" + (alias.PrintedCode is null ? "" : $" (codice {alias.PrintedCode})"),
        _ => payload.GetType().Name
    };
}

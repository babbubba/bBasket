using bBasket.Domain.Pricing;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace bBasket.Api.Market;

/// <summary>
/// Projection of private price sources into the shared market (spec 03 lifecycle point 4, spec 06). One deterministic
/// evaluation (<see cref="PricePublicationPolicy"/>) drives every trigger: revision published/corrected/relinked, void,
/// authorization grant/revoke, catalog identity change, backfill. Everything runs in the caller's transaction (no outbox:
/// the unique source/revision/rule index plus the locks below make a retry a no-op), and an observation exists only
/// through a source: Published sources own one active observation, every other state deactivates it.
///
/// Price transitions take a shared catalog gate and a workspace Price lock before touching receipt or authorization rows.
/// A decision takes the workspace lock exclusively, including the first grant when no authorization row exists. Catalog
/// changes that can re-evaluate prices take the catalog gate exclusively before touching catalog or authorization rows.
/// Within those locks a publisher reads the current authorization version and holds it through commit.
///
/// The deploy option <see cref="PricePublicationOptions.TrustExtractedAmounts"/> (ADR-36 addendum of 2026-12-09) is read once per
/// evaluation and passed to the policy with the facts: every trigger above (confirm, relink, grant, catalog change, backfill,
/// owner re-evaluation) goes through <see cref="ReevaluateAsync"/>, the only writer of Published sources and of active observations.
/// </summary>
internal sealed class PriceProjection(BasketDbContext db, TimeProvider clock, IOptionsMonitor<PricePublicationOptions> publication)
{
    /// <summary>A revision being published in the caller's transaction (its receipt row is not yet updated).</summary>
    internal sealed record Publishing(Guid ReceiptId, Guid RevisionId);

    internal Task LockCatalogGateAsync(bool exclusive, CancellationToken ct) => exclusive
        ? db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended('price-catalog-projection', 19))", ct)
        : db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended('price-catalog-projection', 19))", ct);

    internal async Task LockReceiptPublicationAsync(Guid workspaceId, CancellationToken ct)
    {
        await LockCatalogGateAsync(exclusive: false, ct);
        var key = AuthorizationLockKey(workspaceId);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock_shared(hashtextextended({key}, 19))", ct);
    }

    internal static string AuthorizationLockKey(Guid workspaceId) => $"authorization:{workspaceId:N}:Price";

    // ---- Triggers --------------------------------------------------------------------------------------------------

    /// <summary>
    /// New revision (confirm, correction, relink): withdraws the previous revision's sources and records, then evaluates,
    /// the new revision's product lines. The receipt row is locked by the caller.
    /// </summary>
    internal async Task RevisionPublishedAsync(ReceiptRevision revision, ReceiptLineVersion[] lines, DateTimeOffset now, CancellationToken ct)
    {
        await WithdrawReceiptAsync(revision.ReceiptId, PriceSourceReasons.ReceiptRevisionSuperseded, now, ct);

        var created = new List<Guid>();
        foreach (var line in lines.Where(row => row.Kind == ReceiptLineKind.Product))
        {
            var source = new PriceObservationSource
            {
                Id = Guid.NewGuid(), WorkspaceId = revision.WorkspaceId, ReceiptId = revision.ReceiptId, RevisionId = revision.Id,
                LineIdentityId = line.LineIdentityId, LineVersionId = line.Id, RuleVersion = PricePublicationPolicy.RuleVersion,
                Status = PriceSourceStatus.PendingReview, Reason = PriceSourceReasons.Evaluating, UpdatedAt = now
            };
            db.PriceObservationSources.Add(source);
            created.Add(source.Id);
        }
        if (created.Count == 0) return;
        await db.SaveChangesAsync(ct);
        await ReevaluateAsync(created.ToArray(), new Publishing(revision.ReceiptId, revision.Id), ct);
    }

    /// <summary>Receipt voided: every live source and observation of the receipt is withdrawn (terminal).</summary>
    internal async Task WithdrawReceiptAsync(Guid receiptId, string reason, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<SourceObservationRow>($"""
            SELECT id AS "SourceId", observation_id AS "ObservationId" FROM personal.price_observation_sources
            WHERE receipt_id = {receiptId} AND status <> 'Withdrawn' ORDER BY id FOR UPDATE
            """).ToListAsync(ct);
        if (rows.Count == 0) return;
        var observations = rows.Where(row => row.ObservationId.HasValue).Select(row => row.ObservationId!.Value).Order().ToArray();
        await LockObservationsAsync(observations, ct);
        var sources = rows.Select(row => row.SourceId).ToArray();
        await db.Database.ExecuteSqlAsync($"""
            UPDATE personal.price_observation_sources SET status = 'Withdrawn', reason = {reason}, updated_at = {now}
            WHERE id = ANY({sources})
            """, ct);
        await DeactivateObservationsAsync(observations, now, ct);
    }

    /// <summary>
    /// Authorization decision of the workspace (the caller holds the authorization row FOR UPDATE and has saved the new
    /// version). Grant: idempotent backfill of the current revisions of Active receipts, then every live source is
    /// re-evaluated (publishes what is eligible, never reopens a receipt). Revoke: every live source is re-evaluated,
    /// which withdraws the workspace's observations in the same transaction as the decision.
    /// </summary>
    internal async Task AuthorizationChangedAsync(Guid workspaceId, bool authorized, CancellationToken ct)
    {
        if (authorized) await BackfillAsync(workspaceId, ct);
        await ReevaluateWorkspaceAsync(workspaceId, ct);
    }

    /// <summary>
    /// A product, format, store or chain changed status (suspension, reinstate, deprecation, merge): the sources whose line (or
    /// whose revision's store, or that store's chain) points at it are re-evaluated across workspaces. The caller holds the changed
    /// catalog row. A store counts as verified only while its chain is Verified too.
    /// </summary>
    internal async Task IdentityChangedAsync(ProposalTargetType type, Guid id, CancellationToken ct)
    {
        var ids = type switch
        {
            ProposalTargetType.CommercialProduct => await db.Database.SqlQuery<Guid>($"""
                SELECT s.id AS "Value" FROM personal.price_observation_sources s
                JOIN personal.receipt_line_versions l ON l.id = s.line_version_id
                WHERE s.status <> 'Withdrawn' AND l.product_id = {id} ORDER BY s.id
                """).ToListAsync(ct),
            ProposalTargetType.ProductFormat => await db.Database.SqlQuery<Guid>($"""
                SELECT s.id AS "Value" FROM personal.price_observation_sources s
                JOIN personal.receipt_line_versions l ON l.id = s.line_version_id
                WHERE s.status <> 'Withdrawn' AND l.format_id = {id} ORDER BY s.id
                """).ToListAsync(ct),
            ProposalTargetType.Store => await db.Database.SqlQuery<Guid>($"""
                SELECT s.id AS "Value" FROM personal.price_observation_sources s
                JOIN personal.receipt_revisions r ON r.id = s.revision_id
                WHERE s.status <> 'Withdrawn' AND r.store_id = {id} ORDER BY s.id
                """).ToListAsync(ct),
            ProposalTargetType.RetailChain => await db.Database.SqlQuery<Guid>($"""
                SELECT s.id AS "Value" FROM personal.price_observation_sources s
                JOIN personal.receipt_revisions r ON r.id = s.revision_id
                JOIN catalog.stores st ON st.id = r.store_id
                WHERE s.status <> 'Withdrawn' AND st.chain_id = {id} ORDER BY s.id
                """).ToListAsync(ct),
            _ => []
        };
        await ReevaluateAsync(ids.ToArray(), null, ct);
    }

    /// <summary>
    /// Creates the missing sources of the current revisions of the workspace's Active receipts (history confirmed before the
    /// projection existed) without reopening them. Idempotent: the unique source/revision/rule index absorbs repeats.
    /// A line of a revision that already has a source under any rule version (for example one created under eligibility-v1)
    /// gets no second one: a rule change never creates a parallel source, so it can never publish the same line twice. The
    /// existing source is re-evaluated with the current policy by the caller (history NotAssessed keeps its eligibility, D4).
    /// </summary>
    internal async Task BackfillAsync(Guid workspaceId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var rule = PricePublicationPolicy.RuleVersion;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO personal.price_observation_sources
                (id, workspace_id, receipt_id, revision_id, line_identity_id, line_version_id, rule_version, status, reason, updated_at)
            SELECT gen_random_uuid(), r.workspace_id, r.id, r.published_revision_id, l.line_identity_id, l.id, {rule}, 'PendingReview', 'Evaluating', {now}
            FROM personal.receipts r
            JOIN personal.receipt_line_versions l ON l.receipt_id = r.id AND l.snapshot_id = r.published_revision_id AND l.is_published
            WHERE r.workspace_id = {workspaceId} AND r.status = 'Active' AND r.published_revision_id IS NOT NULL AND l.kind = 'Product'
                AND NOT EXISTS (SELECT 1 FROM personal.price_observation_sources existing
                    WHERE existing.workspace_id = r.workspace_id AND existing.revision_id = r.published_revision_id
                        AND existing.line_identity_id = l.line_identity_id)
            ON CONFLICT (workspace_id, revision_id, line_identity_id, rule_version) DO NOTHING
            """, ct);
    }

    /// <summary>Operational backfill of every workspace with an active Price authorization (<c>--backfill-prices</c>).</summary>
    internal async Task<int> BackfillAllAsync(CancellationToken ct)
    {
        var workspaces = await db.Database.SqlQuery<Guid>($"""
            SELECT workspace_id AS "Value" FROM personal.contribution_authorizations
            WHERE type = 'Price' AND scope_id IS NULL AND is_current AND is_authorized ORDER BY workspace_id
            """).ToListAsync(ct);
        foreach (var workspace in workspaces)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await LockCatalogGateAsync(exclusive: false, ct);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({AuthorizationLockKey(workspace)}, 19))", ct);
            await AuthorizationChangedAsync(workspace, true, ct);
            await transaction.CommitAsync(ct);
        }
        return workspaces.Count;
    }

    /// <summary>How many live sources an evaluation looked at (after the locks) and how many of them changed status, reason or observation.</summary>
    internal sealed record Reevaluation(int Evaluated, int Changed);

    internal async Task<Reevaluation> ReevaluateWorkspaceAsync(Guid workspaceId, CancellationToken ct)
    {
        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM personal.price_observation_sources WHERE workspace_id = {workspaceId} AND status <> 'Withdrawn' ORDER BY id
            """).ToListAsync(ct);
        return await ReevaluateAsync(ids.ToArray(), null, ct);
    }

    /// <summary>Re-evaluates the live sources of the given receipts of one workspace (the owner's retry after correcting a receipt).</summary>
    internal async Task<Reevaluation> ReevaluateReceiptsAsync(Guid workspaceId, Guid[] receiptIds, CancellationToken ct)
    {
        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM personal.price_observation_sources
            WHERE workspace_id = {workspaceId} AND receipt_id = ANY({receiptIds}) AND status <> 'Withdrawn' ORDER BY id
            """).ToListAsync(ct);
        return await ReevaluateAsync(ids.ToArray(), null, ct);
    }

    // ---- Evaluation ------------------------------------------------------------------------------------------------

    /// <summary>Evaluates and applies the given sources under the lock order; returns how many live ones were evaluated and changed.</summary>
    internal async Task<Reevaluation> ReevaluateAsync(Guid[] sourceIds, Publishing? publishing, CancellationToken ct)
    {
        if (sourceIds.Length == 0) return new Reevaluation(0, 0);
        var now = clock.GetUtcNow();
        var extractedAmountsTrusted = publication.CurrentValue.TrustExtractedAmounts;
        var refs = await db.Database.SqlQuery<IdentityRefRow>($"""
            SELECT s.workspace_id AS "WorkspaceId", l.product_id AS "ProductId", l.format_id AS "FormatId", r.store_id AS "StoreId"
            FROM personal.price_observation_sources s
            JOIN personal.receipt_line_versions l ON l.id = s.line_version_id
            JOIN personal.receipt_revisions r ON r.id = s.revision_id
            WHERE s.id = ANY({sourceIds})
            """).ToListAsync(ct);
        var authorizations = await LockAuthorizationsAsync(refs.Select(row => row.WorkspaceId).Distinct().Order().ToArray(), ct);
        var catalog = await LockCatalogAsync(
            refs.Where(row => row.ProductId.HasValue).Select(row => row.ProductId!.Value).Distinct().Order().ToArray(),
            refs.Where(row => row.FormatId.HasValue).Select(row => row.FormatId!.Value).Distinct().Order().ToArray(),
            refs.Where(row => row.StoreId.HasValue).Select(row => row.StoreId!.Value).Distinct().Order().ToArray(), ct);
        var locked = await db.Database.SqlQuery<SourceObservationRow>($"""
            SELECT id AS "SourceId", observation_id AS "ObservationId" FROM personal.price_observation_sources
            WHERE id = ANY({sourceIds}) ORDER BY id FOR UPDATE
            """).ToListAsync(ct);
        var observationIds = locked.Where(row => row.ObservationId.HasValue).Select(row => row.ObservationId!.Value).Order().ToArray();
        await LockObservationsAsync(observationIds, ct);

        // State read after the locks (READ COMMITTED sees whatever committed while we waited).
        var sources = await db.PriceObservationSources.IgnoreQueryFilters().AsNoTracking()
            .Where(row => sourceIds.Contains(row.Id) && row.Status != PriceSourceStatus.Withdrawn).OrderBy(row => row.Id).ToListAsync(ct);
        if (sources.Count == 0) return new Reevaluation(0, 0);
        var receiptIds = sources.Select(row => row.ReceiptId).Distinct().ToArray();
        var revisionIds = sources.Select(row => row.RevisionId).Distinct().ToArray();
        var lineIds = sources.Select(row => row.LineVersionId).Distinct().ToArray();
        var receipts = await db.Receipts.IgnoreQueryFilters().AsNoTracking().Where(row => receiptIds.Contains(row.Id)).ToDictionaryAsync(row => row.Id, ct);
        var revisions = await db.ReceiptRevisions.IgnoreQueryFilters().AsNoTracking().Where(row => revisionIds.Contains(row.Id)).ToDictionaryAsync(row => row.Id, ct);
        var lines = await db.ReceiptLineVersions.IgnoreQueryFilters().AsNoTracking().Where(row => lineIds.Contains(row.Id)).ToDictionaryAsync(row => row.Id, ct);
        var components = await DiscountFacts.LoadAsync(db.EconomicComponents.IgnoreQueryFilters(), receiptIds, revisionIds, ct);
        var observations = await db.PriceObservations.AsNoTracking().Where(row => observationIds.Contains(row.Id)).ToDictionaryAsync(row => row.Id, ct);

        var decisions = new List<(PriceObservationSource Source, ReceiptRevision Revision, ReceiptLineVersion Line, PriceSourceDecision Decision, Guid? AuthorizationId)>();
        foreach (var source in sources)
        {
            var receipt = receipts[source.ReceiptId];
            var revision = revisions[source.RevisionId];
            var line = lines[source.LineVersionId];
            authorizations.TryGetValue(source.WorkspaceId, out var authorization);
            var isPublishing = publishing is not null && publishing.ReceiptId == source.ReceiptId;
            var discounts = DiscountFacts.For(components[source.RevisionId], line.Id);
            var facts = new PriceSourceFacts
            {
                ReceiptActive = isPublishing || receipt.Status == ReceiptStatus.Active,
                RevisionCurrent = isPublishing ? publishing!.RevisionId == source.RevisionId : receipt.PublishedRevisionId == source.RevisionId,
                Reconciled = revision.ReconciliationStatus == ReconciliationStatus.Reconciled,
                LineKind = line.Kind switch
                {
                    ReceiptLineKind.Product => PriceLineKind.Product, ReceiptLineKind.Return => PriceLineKind.Return,
                    ReceiptLineKind.Deposit => PriceLineKind.Deposit, _ => PriceLineKind.Service
                },
                ProductId = line.ProductId, ProductVerified = line.ProductId is { } p && catalog.Products.GetValueOrDefault(p) == CatalogStatus.Verified,
                StoreId = revision.StoreId, StoreVerified = revision.StoreId is { } s && catalog.Stores.GetValueOrDefault(s),
                FormatId = line.FormatId,
                FormatVerified = line.FormatId is { } f && catalog.Formats.GetValueOrDefault(f)?.Status == CatalogStatus.Verified,
                Format = line.FormatId is { } fid && catalog.Formats.GetValueOrDefault(fid) is { } format
                    ? new FormatFact(format.NetQuantity, format.NetUnit, format.DrainedQuantity, format.DrainedUnit, format.PackCount, format.QuantityPerPiece)
                    : null,
                Currency = revision.Currency, Quantity = line.Quantity,
                QuantityKnown = line.QuantitySource != ValueOrigin.Unknown, SaleUnit = line.SaleUnit,
                PrintedUnitPrice = line.PrintedUnitPrice, NetAmount = line.NetAmount,
                LineDiscounts = discounts.LineDiscounts,
                // Re-review N1: what the owner's word covers, and whatever else is attached to the line.
                ShownAmount = line.ManualLineAmount ?? line.PrintedAmount,
                OtherLineComponents = DiscountFacts.HasOtherComponents(components[source.RevisionId], line.Id),
                UnattributedDocumentDiscount = discounts.UnattributedDocumentDiscount,
                Authorized = authorization?.IsAuthorized == true,
                // ADR-36 (D2): every trigger (publish, relink, backfill, grant, identity change) passes through this one gate.
                // A Manual line that shows its extracted amount is read as Unverified (LineAmountAssociations.Effective).
                AmountAssociation = LineAmountAssociations.Effective(line.AmountAssociation, line.ManualLineAmount, line.PrintedAmount),
                // ADR-36 addendum (2026-12-09): with the deploy default only the owner's word publishes an amount.
                ExtractedAmountsTrusted = extractedAmountsTrusted
            };
            decisions.Add((source, revision, line, PricePublicationPolicy.Decide(facts), authorization?.Id));
        }

        // Withdrawals and deactivations first: a line identity never has two Published sources, not even inside this call.
        var changed = 0;
        foreach (var item in decisions.OrderBy(row => row.Decision.IsPublished ? 1 : 0).ThenBy(row => row.Source.Id))
        {
            var (source, revision, line, decision, authorizationId) = item;
            var status = decision.Outcome switch
            {
                PriceSourceOutcome.Published => PriceSourceStatus.Published,
                PriceSourceOutcome.PendingIdentity => PriceSourceStatus.PendingIdentity,
                PriceSourceOutcome.PendingAuthorization => PriceSourceStatus.PendingAuthorization,
                PriceSourceOutcome.PendingReview => PriceSourceStatus.PendingReview,
                PriceSourceOutcome.Ineligible => PriceSourceStatus.Ineligible,
                _ => PriceSourceStatus.Withdrawn
            };
            var observation = source.ObservationId is { } existing ? observations.GetValueOrDefault(existing) : null;
            var observationId = source.ObservationId;
            var observationChanged = false;
            if (decision.IsPublished)
            {
                if (observation is null)
                {
                    observationId = Guid.NewGuid();
                    await InsertObservationAsync(observationId.Value, line, revision, decision, now, ct);
                    observationChanged = true;
                }
                else if (!observation.IsActive)
                {
                    // The revision and its format are immutable. Re-verification reactivates the saved values.
                    await db.Database.ExecuteSqlAsync($"""
                        UPDATE pricing.price_observations SET is_active = true, updated_at = {now} WHERE id = {observation.Id}
                        """, ct);
                    observationChanged = true;
                }
            }
            else if (observation is { IsActive: true })
            {
                await DeactivateObservationsAsync([observation.Id], now, ct);
                observationChanged = true;
            }

            var unchanged = source.Status == status && source.Reason == decision.Reason && source.ObservationId == observationId &&
                source.AuthorizationId == authorizationId;
            if (unchanged && !observationChanged) continue;
            changed++;
            if (unchanged) continue;
            await db.Database.ExecuteSqlAsync($"""
                UPDATE personal.price_observation_sources SET status = {status.ToString()}, reason = {decision.Reason},
                    authorization_id = {authorizationId}, observation_id = {observationId}, updated_at = {now}
                WHERE id = {source.Id}
                """, ct);
        }
        return new Reevaluation(sources.Count, changed);
    }

    // ---- Locks -----------------------------------------------------------------------------------------------------

    internal sealed class AuthorizationState
    {
        public Guid Id { get; set; }
        public Guid WorkspaceId { get; set; }
        public bool IsAuthorized { get; set; }
        public long Version { get; set; }
    }

    internal async Task<Dictionary<Guid, AuthorizationState>> LockAuthorizationsAsync(Guid[] workspaces, CancellationToken ct)
        => (await db.Database.SqlQuery<AuthorizationState>($"""
            SELECT id AS "Id", workspace_id AS "WorkspaceId", is_authorized AS "IsAuthorized", version AS "Version"
            FROM personal.contribution_authorizations
            WHERE workspace_id = ANY({workspaces}) AND type = 'Price' AND scope_id IS NULL AND is_current
            ORDER BY workspace_id FOR SHARE
            """).ToListAsync(ct)).ToDictionary(row => row.WorkspaceId);

    private sealed class CatalogState
    {
        public Dictionary<Guid, CatalogStatus> Products { get; } = [];
        public Dictionary<Guid, FormatRow> Formats { get; } = [];
        public Dictionary<Guid, bool> Stores { get; } = [];
    }

    private async Task<CatalogState> LockCatalogAsync(Guid[] products, Guid[] formats, Guid[] stores, CancellationToken ct)
    {
        var state = new CatalogState();
        foreach (var row in await db.Database.SqlQuery<StatusRow>($"""
                     SELECT id AS "Id", status AS "Status" FROM catalog.commercial_products WHERE id = ANY({products}) ORDER BY id FOR SHARE
                     """).ToListAsync(ct))
            state.Products[row.Id] = Enum.Parse<CatalogStatus>(row.Status);
        foreach (var row in await db.Database.SqlQuery<FormatRow>($"""
                     SELECT id AS "Id", status AS "StatusText", net_quantity AS "NetQuantity", net_unit AS "NetUnit",
                         drained_quantity AS "DrainedQuantity", drained_unit AS "DrainedUnit", pack_count AS "PackCount",
                         quantity_per_piece AS "QuantityPerPiece"
                     FROM catalog.product_formats WHERE id = ANY({formats}) ORDER BY id FOR SHARE
                     """).ToListAsync(ct))
            state.Formats[row.Id] = row;
        // VerifiedStoreQuery in SQL (store and chain Verified), read under the row locks this evaluation holds.
        foreach (var row in await db.Database.SqlQuery<StoreRow>($"""
                     SELECT s.id AS "Id", (s.is_verified AND c.status = 'Verified') AS "IsVerified"
                     FROM catalog.stores s JOIN catalog.retail_chains c ON c.id = s.chain_id
                     WHERE s.id = ANY({stores}) ORDER BY s.id FOR SHARE
                     """).ToListAsync(ct))
            state.Stores[row.Id] = row.IsVerified;
        return state;
    }

    private Task LockObservationsAsync(Guid[] ids, CancellationToken ct)
        => ids.Length == 0 ? Task.CompletedTask : db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM pricing.price_observations WHERE id = ANY({ids}) ORDER BY id FOR UPDATE
            """).ToListAsync(ct);

    // ---- Observation writes (raw SQL: they never touch the change tracker of the surrounding flow) ------------------

    private Task DeactivateObservationsAsync(Guid[] ids, DateTimeOffset now, CancellationToken ct)
        => ids.Length == 0 ? Task.CompletedTask : db.Database.ExecuteSqlAsync($"""
            UPDATE pricing.price_observations SET is_active = false, updated_at = {now} WHERE id = ANY({ids}) AND is_active
            """, ct);

    private Task InsertObservationAsync(Guid id, ReceiptLineVersion line, ReceiptRevision revision, PriceSourceDecision decision,
        DateTimeOffset now, CancellationToken ct)
    {
        var o = Build(id, line, revision, decision, now);
        return db.Database.ExecuteSqlAsync($"""
            INSERT INTO pricing.price_observations (id, product_id, format_id, store_id, local_day, currency, sale_quantity, sale_unit,
                printed_unit_price, market_comparable_amount, unit_sale_price, attribution_status, promotion_kind, normalized_value, basis,
                denominator, denominator_unit, physical_total_quantity, format_net_quantity, format_net_unit, format_drained_quantity,
                format_drained_unit, format_pack_count, format_quantity_per_piece, format_per_piece_unit, derivation_rule_version,
                quality_status, is_active, created_at, updated_at)
            VALUES ({id}, {o.ProductId}, {o.FormatId}, {o.StoreId}, {o.LocalDay}, {o.Currency}, {o.SaleQuantity}, {o.SaleUnit.ToString()},
                {o.PrintedUnitPrice}, {o.MarketComparableAmount}, {o.UnitSalePrice}, {o.AttributionStatus.ToString()}, {o.PromotionKind.ToString()},
                {o.NormalizedValue}, {o.Basis.ToString()}, {o.Denominator}, {o.DenominatorUnit.ToString()}, {o.PhysicalTotalQuantity},
                {o.FormatNetQuantity}, {o.FormatNetUnit?.ToString()}, {o.FormatDrainedQuantity}, {o.FormatDrainedUnit?.ToString()},
                {o.FormatPackCount}, {o.FormatQuantityPerPiece}, {o.FormatPerPieceUnit?.ToString()}, {o.DerivationRuleVersion},
                {o.QualityStatus.ToString()}, true, {now}, {now})
            """, ct);
    }

    private static PriceObservation Build(Guid id, ReceiptLineVersion line, ReceiptRevision revision, PriceSourceDecision decision, DateTimeOffset now)
    {
        var price = decision.Price!;
        var format = price.FormatSnapshot;
        return new PriceObservation
        {
            Id = id, ProductId = line.ProductId!.Value, FormatId = line.FormatId, StoreId = revision.StoreId!.Value, LocalDay = revision.PurchaseDate,
            Currency = price.Currency!.ToUpperInvariant(), SaleQuantity = price.SaleQuantity!.Value, SaleUnit = price.SaleUnit!.Value,
            PrintedUnitPrice = price.PrintedUnitPrice is >= 0m ? price.PrintedUnitPrice : null, MarketComparableAmount = price.Numerator!.Value,
            UnitSalePrice = price.UnitSalePrice!.Value,
            AttributionStatus = decision.PersonalDiscountSeparated ? PriceAttributionStatus.PersonalDiscountSeparated : PriceAttributionStatus.Documented,
            PromotionKind = price.Promotion, NormalizedValue = price.NormalizedValue!.Value, Basis = price.Basis!.Value,
            Denominator = price.Denominator!.Value, DenominatorUnit = price.DenominatorUnit!.Value, PhysicalTotalQuantity = price.PhysicalTotalQuantity,
            FormatNetQuantity = format?.NetQuantity, FormatNetUnit = format?.NetUnit, FormatDrainedQuantity = format?.DrainedQuantity,
            FormatDrainedUnit = format?.DrainedUnit, FormatPackCount = format?.PackCount, FormatQuantityPerPiece = format?.QuantityPerPiece,
            FormatPerPieceUnit = format?.PerPieceUnit, DerivationRuleVersion = price.RuleVersion == PriceNormalizer.RuleVersion
                ? PricePublicationPolicy.RuleVersion : price.RuleVersion,
            QualityStatus = PricePublicationPolicy.QualityOf(price), IsActive = true, CreatedAt = now, UpdatedAt = now
        };
    }

    // ---- Row shapes ------------------------------------------------------------------------------------------------

    private sealed class SourceObservationRow
    {
        public Guid SourceId { get; set; }
        public Guid? ObservationId { get; set; }
    }

    private sealed class IdentityRefRow
    {
        public Guid WorkspaceId { get; set; }
        public Guid? ProductId { get; set; }
        public Guid? FormatId { get; set; }
        public Guid? StoreId { get; set; }
    }

    private sealed class StatusRow
    {
        public Guid Id { get; set; }
        public string Status { get; set; } = "";
    }

    private sealed class StoreRow
    {
        public Guid Id { get; set; }
        public bool IsVerified { get; set; }
    }

    private sealed class FormatRow
    {
        public Guid Id { get; set; }
        public string StatusText { get; set; } = "";
        public CatalogStatus Status => Enum.Parse<CatalogStatus>(StatusText);
        public decimal? NetQuantity { get; set; }
        public string? NetUnit { get; set; }
        public decimal? DrainedQuantity { get; set; }
        public string? DrainedUnit { get; set; }
        public int? PackCount { get; set; }
        public decimal? QuantityPerPiece { get; set; }
    }
}

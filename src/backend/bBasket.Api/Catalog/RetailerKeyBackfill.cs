using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

/// <summary>Two records that the current keys make indistinguishable (left for the curator, never merged).</summary>
public sealed record RetailerKeyCollision(string EntityType, Guid EntityId, Guid ExistingId, string Key);

/// <summary>What one backfill run changed and which collisions it reported; <c>CorrelationId</c> ties the audit rows and the log together.</summary>
public sealed record RetailerKeyBackfillReport(string CorrelationId, int Chains, int LegalEntities, int Stores, IReadOnlyList<RetailerKeyCollision> Collisions,
    int SearchTexts = 0);

/// <summary>
/// Computes the persisted lookup keys that SQL cannot compute, right after the migrations (<c>--migrate</c>, every deploy path): the
/// normalized name of chains and legal entities written before X4, and the <c>address-norm-v1</c> key of stores written with another (or
/// no) normalizer version. Idempotent: rows whose keys are current are not visited. Each change is audited (system actor, one
/// correlation id). A key that would make two records indistinguishable is a collision: nothing is merged; for a chain the second
/// name key is left empty (unique per country), for a store the new key is kept; the record gets an open curator review item
/// (<see cref="CollisionReason"/>) and the collision is reported to the caller, which logs it. The curator's decision is final: a chain
/// that is no longer Verified, or whose collision item was resolved (acknowledged or deprecated), is not looked at again, so a later
/// run neither reopens nor re-reports it. Last, the store search column is filled where it was never computed or was computed by another
/// version of its rule (<see cref="StoreSearchText.Version"/>; no audit: derived index text).
/// </summary>
public static class RetailerKeyBackfill
{
    public const string CollisionReason = "BackfillKeyCollision";
    private const string Source = "migrate-backfill";

    public static async Task<RetailerKeyBackfillReport> RunAsync(BasketDbContext db, CancellationToken ct)
    {
        var correlation = "backfill-" + Guid.NewGuid().ToString("N");
        var collisions = new List<RetailerKeyCollision>();
        var now = DateTimeOffset.UtcNow;
        // A collision still present on a later run is reported again, but gets one open review item only.
        var reviewed = (await db.CatalogReviewItems.AsNoTracking().Where(row => row.Reason == CollisionReason && row.Status == ReviewItemStatus.Open)
            .Select(row => row.EntityId).ToArrayAsync(ct)).ToHashSet();

        // 1. Chain names: unique per country. The oldest record (by id) keeps a contested key. Only Verified chains without a resolved
        // collision: the curator's acknowledgement or deprecation closes the case for good.
        var settled = db.CatalogReviewItems.Where(item => item.Reason == CollisionReason && item.Status == ReviewItemStatus.Resolved &&
            item.EntityType == ProposalTargetType.RetailChain);
        var chains = await db.RetailChains.Where(row => row.NormalizedName == null && row.Status == CatalogStatus.Verified &&
            !settled.Any(item => item.EntityId == row.Id)).OrderBy(row => row.Id).ToListAsync(ct);
        var chainCount = 0;
        foreach (var chain in chains)
        {
            var key = RetailerNormalizer.NameKey(chain.CanonicalName);
            if (key is null) continue;
            var existing = await db.RetailChains.AsNoTracking().Where(row => row.Country == chain.Country && row.NormalizedName == key && row.Id != chain.Id)
                .Select(row => (Guid?)row.Id).FirstOrDefaultAsync(ct)
                ?? db.RetailChains.Local.FirstOrDefault(row => row.Id != chain.Id && row.Country == chain.Country && row.NormalizedName == key)?.Id;
            if (existing is { } other)
            {
                Collide(ProposalTargetType.RetailChain, chain.Id, other, key);
                continue;
            }
            chain.NormalizedName = key;
            Audit(ProposalTargetType.RetailChain, chain.Id, ["NormalizedName"]);
            chainCount++;
        }
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        // 2. Legal names: without VAT the name is the identity, so an equal name of another VAT-less entity is reported.
        var legalCount = 0;
        var legals = await db.RetailerLegalEntities.Where(row => row.NormalizedName == null).OrderBy(row => row.Id).ToListAsync(ct);
        foreach (var legal in legals)
        {
            var key = RetailerNormalizer.NameKey(legal.LegalName);
            if (key is null) continue;
            legal.NormalizedName = key;
            Audit(ProposalTargetType.RetailerLegalEntity, legal.Id, ["NormalizedName"]);
            legalCount++;
            if (legal.VatNumber is not null) continue;
            var existing = await db.RetailerLegalEntities.AsNoTracking().Where(row => row.Country == legal.Country && row.VatNumber == null &&
                    row.NormalizedName == key && row.Id != legal.Id).Select(row => (Guid?)row.Id).FirstOrDefaultAsync(ct)
                ?? db.RetailerLegalEntities.Local.FirstOrDefault(row => row.Id != legal.Id && row.Country == legal.Country && row.VatNumber == null &&
                    row.NormalizedName == key)?.Id;
            if (existing is { } other) Collide(ProposalTargetType.RetailerLegalEntity, legal.Id, other, key);
        }
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        // 3. Store address keys (street + civic): two stores of a chain that now share key and postal code, one of them without a code,
        // are what the approval would call the same store.
        var storeCount = 0;
        while (true)
        {
            var batch = await db.Stores.Where(row => row.AddressNormalizerVersion != AddressNormalizer.Version || row.AddressNormalizerVersion == null)
                .OrderBy(row => row.Id).Take(500).ToArrayAsync(ct);
            if (batch.Length == 0) break;
            foreach (var store in batch)
            {
                var previous = store.NormalizedAddress;
                // The printed text is kept; key and version are recomputed together (a store without an address keeps a null key).
                store.SetAddress(store.Address);
                Audit(ProposalTargetType.Store, store.Id, ["AddressNormalizerVersion", "NormalizedAddress"]);
                storeCount++;
                if (store.NormalizedAddress is not { } key || key == previous) continue;
                var others = await db.Stores.AsNoTracking().Where(row => row.ChainId == store.ChainId && row.Id != store.Id && row.NormalizedAddress == key &&
                        (store.PostalCode == null || row.PostalCode == null || row.PostalCode == store.PostalCode) &&
                        (store.VerifiedStoreCode == null || row.VerifiedStoreCode == null))
                    .OrderBy(row => row.Id).Select(row => row.Id).Take(1).ToArrayAsync(ct);
                var local = batch.FirstOrDefault(row => row.Id != store.Id && row.ChainId == store.ChainId && row.NormalizedAddress == key &&
                    (store.PostalCode == null || row.PostalCode == null || row.PostalCode == store.PostalCode) &&
                    (store.VerifiedStoreCode == null || row.VerifiedStoreCode == null) && row.AddressNormalizerVersion == AddressNormalizer.Version);
                if (others.Length > 0) Collide(ProposalTargetType.Store, store.Id, others[0], key);
                else if (local is not null) Collide(ProposalTargetType.Store, store.Id, local.Id, key);
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }

        // 4. The store search column of rows written before it existed or with another version of its rule (stores saved above already
        // got the current one from SaveChanges). Every refreshed row gets the current version, so the loop ends.
        var searchCount = 0;
        while (true)
        {
            var batch = await db.Stores.Where(row => row.SearchText == null || row.SearchTextVersion == null ||
                    row.SearchTextVersion != StoreSearchText.Version)
                .OrderBy(row => row.Id).Take(500).ToArrayAsync(ct);
            if (batch.Length == 0) break;
            foreach (var store in batch) store.RefreshSearchText();
            searchCount += batch.Length;
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }

        return new RetailerKeyBackfillReport(correlation, chainCount, legalCount, storeCount, collisions, searchCount);

        void Audit(ProposalTargetType type, Guid id, string[] changed)
            => CatalogAudit.Record(db, type.ToString(), id, "KeyRecomputed", null, correlation, new { source = Source, changed });

        void Collide(ProposalTargetType type, Guid id, Guid existing, string key)
        {
            collisions.Add(new RetailerKeyCollision(type.ToString(), id, existing, key));
            if (!reviewed.Add(id)) return;
            db.CatalogReviewItems.Add(new CatalogReviewItem
            {
                Id = Guid.NewGuid(), EntityType = type, EntityId = id, Reason = CollisionReason, Status = ReviewItemStatus.Open, CreatedAt = now
            });
            CatalogAudit.Record(db, type.ToString(), id, "KeyCollisionReported", null, correlation, new { source = Source, existing });
        }
    }
}

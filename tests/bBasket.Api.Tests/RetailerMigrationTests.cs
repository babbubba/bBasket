using bBasket.Api.Catalog;
using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// X4Retailers upgrade path: a database of the released schema (up to <c>OrProviderSettings</c>) with existing chains, legal
/// entities and stores is migrated and backfilled exactly as <c>--migrate</c> does, and a fresh database migrates and backfills to
/// nothing. Isolated throw-away databases; synthetic rows only.
/// </summary>
public sealed class RetailerMigrationTests
{
    private const string Released = "20261202103805_OrProviderSettings";

    [PostgresFact]
    public async Task The_released_schema_with_retailer_data_upgrades_and_the_backfill_reports_collisions()
    {
        await using var database = await IsolatedAsync();
        await using (var db = database.Context())
            await db.GetService<IMigrator>().MigrateAsync(Released);

        // Released rows: two chains whose names now share one key, VAT-less legal entities with one name, and stores whose old
        // address key included postal code and city (one of them the same place as a coded store), plus an unverified store.
        Guid C(int n) => new($"00000000-0000-0000-0000-0000000000{n:00}");
        await using (var db = database.Context())
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO catalog.retail_chains (id, canonical_name, country, aliases) VALUES
                    ({C(1)}, 'Catena Upgrade', 'IT', ARRAY['CU']), ({C(2)}, 'catena  upgrade!', 'IT', ARRAY[]::text[]);
                INSERT INTO catalog.retailer_legal_entities (id, legal_name, country, vat_number) VALUES
                    ({C(11)}, 'Societa Upgrade', 'IT', '12345678901'), ({C(12)}, 'SOCIETA UPGRADE', 'IT', NULL), ({C(13)}, 'Società Upgrade', 'IT', NULL);
                INSERT INTO catalog.stores (id, chain_id, legal_entity_id, verified_store_code, address, normalized_address, city, postal_code, country, is_verified) VALUES
                    ({C(21)}, {C(1)}, {C(11)}, 'PV1', 'Via Upgrade 7', 'VIA UPGRADE 7', 'Roma', '00100', 'IT', TRUE),
                    ({C(22)}, {C(1)}, NULL, NULL, 'Via Upgrade 7, 00100 Roma', 'VIA UPGRADE 7 00100 ROMA', 'Roma', '00100', 'IT', TRUE),
                    ({C(23)}, {C(1)}, NULL, NULL, 'P.zza Altra 1', 'PZZA ALTRA 1', NULL, NULL, 'IT', FALSE),
                    ({C(24)}, {C(2)}, NULL, NULL, NULL, NULL, NULL, NULL, 'IT', TRUE);
                """);
        }

        await using (var db = database.Context()) await db.Database.MigrateAsync();
        await using (var db = database.Context())
        {
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            // The status columns keep the released meaning: curator records are verified, an unverified store is only proposed.
            Assert.All(await db.RetailChains.AsNoTracking().ToListAsync(), row => Assert.Equal((CatalogStatus.Verified, (string?)null), (row.Status, row.NormalizedName)));
            Assert.All(await db.RetailerLegalEntities.AsNoTracking().ToListAsync(), row => Assert.Equal(CatalogStatus.Verified, row.Status));
            var stores = await db.Stores.AsNoTracking().ToDictionaryAsync(row => row.Id);
            Assert.Equal((CatalogStatus.Verified, true, "PV1"), (stores[C(21)].Status, stores[C(21)].IsVerified, stores[C(21)].VerifiedStoreCode));
            Assert.Equal((CatalogStatus.Proposed, false), (stores[C(23)].Status, stores[C(23)].IsVerified));
            Assert.All(stores.Values, row => Assert.Null(row.AddressNormalizerVersion));
        }

        RetailerKeyBackfillReport report;
        await using (var db = database.Context()) report = await RetailerKeyBackfill.RunAsync(db, default);
        Assert.Equal((1, 3, 4), (report.Chains, report.LegalEntities, report.Stores));
        Assert.Equal(new[]
        {
            new RetailerKeyCollision("RetailChain", C(2), C(1), "CATENA UPGRADE"),
            new RetailerKeyCollision("RetailerLegalEntity", C(13), C(12), "SOCIETA UPGRADE"),
            new RetailerKeyCollision("Store", C(22), C(21), "VIA UPGRADE 7")
        }, report.Collisions.ToArray());

        await using (var db = database.Context())
        {
            var chains = await db.RetailChains.AsNoTracking().ToDictionaryAsync(row => row.Id);
            Assert.Equal(("CATENA UPGRADE", (string?)null), (chains[C(1)].NormalizedName, chains[C(2)].NormalizedName));
            Assert.Equal(["CU"], chains[C(1)].Aliases);
            Assert.All(await db.RetailerLegalEntities.AsNoTracking().ToListAsync(), row => Assert.Equal("SOCIETA UPGRADE", row.NormalizedName));
            var stores = await db.Stores.AsNoTracking().ToDictionaryAsync(row => row.Id);
            Assert.Equal(new[] { "VIA UPGRADE 7", "VIA UPGRADE 7", "PIAZZA ALTRA 1", "-" },
                new[] { C(21), C(22), C(23), C(24) }.Select(id => stores[id].NormalizedAddress ?? "-").ToArray());
            Assert.All(stores.Values, row => Assert.Equal(AddressNormalizer.Version, row.AddressNormalizerVersion));
            // The printed text is never rewritten.
            Assert.Equal("Via Upgrade 7, 00100 Roma", stores[C(22)].Address);
            var items = await db.CatalogReviewItems.AsNoTracking().Where(row => row.Reason == RetailerKeyBackfill.CollisionReason).ToListAsync();
            Assert.Equal(new[] { C(2), C(13), C(22) }, items.Select(row => row.EntityId).Order().ToArray());
            Assert.All(items, row => Assert.Equal(ReviewItemStatus.Open, row.Status));
            Assert.Equal(8, await db.CatalogAuditEvents.CountAsync(row => row.CorrelationId == report.CorrelationId && row.Action == "KeyRecomputed"));
        }

        // Idempotent: nothing left to recompute; the unresolved chain collision is reported again without a second review item.
        RetailerKeyBackfillReport again;
        await using (var db = database.Context()) again = await RetailerKeyBackfill.RunAsync(db, default);
        Assert.Equal((0, 0, 0), (again.Chains, again.LegalEntities, again.Stores));
        Assert.Equal([C(2)], again.Collisions.Select(row => row.EntityId).ToArray());
        await using (var db = database.Context())
            Assert.Equal(3, await db.CatalogReviewItems.CountAsync(row => row.Reason == RetailerKeyBackfill.CollisionReason));
    }

    [PostgresFact]
    public async Task A_fresh_database_migrates_and_the_backfill_has_nothing_to_do()
    {
        await using var database = await IsolatedAsync();
        await using (var db = database.Context()) await db.Database.MigrateAsync();
        await using (var db = database.Context())
        {
            var report = await RetailerKeyBackfill.RunAsync(db, default);
            Assert.Equal((0, 0, 0, 0), (report.Chains, report.LegalEntities, report.Stores, report.Collisions.Count));
        }
    }

    private static Task<IsolatedDatabase> IsolatedAsync()
    {
        var configured = Environment.GetEnvironmentVariable(IdentityDatabase.ConnectionVariable)!;
        var builder = new Npgsql.NpgsqlConnectionStringBuilder(configured);
        builder.Database = $"{builder.Database ?? "bbasket_test"}_m{Guid.NewGuid():N}";
        return Task.FromResult(new IsolatedDatabase(builder.ConnectionString));
    }

    private sealed class IsolatedDatabase(string connection) : IAsyncDisposable
    {
        public BasketDbContext Context() => new(new DbContextOptionsBuilder<BasketDbContext>().UseNpgsql(connection, postgres =>
            postgres.SetPostgresVersion(18, 0).MigrationsHistoryTable("__ef_migrations_history", "public")).Options);

        public async ValueTask DisposeAsync()
        {
            Npgsql.NpgsqlConnection.ClearAllPools();
            await using var cleanup = Context();
            await cleanup.Database.EnsureDeletedAsync();
        }
    }
}

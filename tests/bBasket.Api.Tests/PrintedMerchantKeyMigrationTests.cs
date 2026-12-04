using bBasket.Api.Catalog;
using bBasket.Api.Receipts;
using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// X4PrintedMerchantKey upgrade path: a database of the released schema (up to <c>X4Retailers</c>) with published revisions is
/// migrated and backfilled as <c>--migrate</c> does; the revisions stay immutable except for their key, written once per version.
/// Isolated throw-away databases; synthetic rows only.
/// </summary>
public sealed class PrintedMerchantKeyMigrationTests
{
    private const string Released = "20261202234549_X4Retailers";

    [PostgresFact]
    public async Task Released_revisions_get_their_key_once_and_stay_immutable()
    {
        await using var database = await IsolatedAsync();
        await using (var db = database.Context())
            await db.GetService<IMigrator>().MigrateAsync(Released);

        Guid C(int n) => new($"00000000-0000-0000-0000-0000000000{n:00}");
        // Two revisions with the same name and street in two postal codes, one with a province only, one without a printed name.
        await using (var db = database.Context())
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO personal.asp_net_users (id, user_name, normalized_user_name, email, normalized_email, email_confirmed,
                    is_active, lockout_enabled, phone_number_confirmed, two_factor_enabled, access_failed_count)
                VALUES ({C(1)}, 'upgrade', 'UPGRADE', 'upgrade@pmk.invalid', 'UPGRADE@PMK.INVALID', TRUE, TRUE, FALSE, FALSE, FALSE, 0);
                INSERT INTO personal.workspaces (id, name, is_active) VALUES ({C(2)}, 'Synthetic upgrade workspace', TRUE);
                INSERT INTO personal.workspace_accesses (workspace_id, user_id, is_active) VALUES ({C(2)}, {C(1)}, TRUE);
                INSERT INTO personal.receipts (id, workspace_id, created_at, status, version) VALUES
                    ({C(11)}, {C(2)}, now(), 'Unpublished', 1), ({C(12)}, {C(2)}, now(), 'Unpublished', 1),
                    ({C(13)}, {C(2)}, now(), 'Unpublished', 1), ({C(14)}, {C(2)}, now(), 'Unpublished', 1);
                INSERT INTO personal.receipt_revisions (id, workspace_id, receipt_id, revision_number, published_by_user_id, published_at,
                    purchase_date, currency, declared_total, computed_due, reconciliation_status, merchant_name, merchant_address) VALUES
                    ({C(21)}, {C(2)}, {C(11)}, 1, {C(1)}, now(), DATE '2024-01-02', 'EUR', 1, 1, 'Reconciled', 'Market Upgrade', 'Via Roma 1, 20100 Milano MI'),
                    ({C(22)}, {C(2)}, {C(12)}, 1, {C(1)}, now(), DATE '2024-01-02', 'EUR', 1, 1, 'Reconciled', 'MARKET  upgrade', 'V. Roma n. 1 - 00100 Roma'),
                    ({C(23)}, {C(2)}, {C(13)}, 1, {C(1)}, now(), DATE '2024-01-02', 'EUR', 1, 1, 'Reconciled', 'Market Upgrade', 'Via Roma 1 MI'),
                    ({C(24)}, {C(2)}, {C(14)}, 1, {C(1)}, now(), DATE '2024-01-02', 'EUR', 1, 1, 'Reconciled', NULL, 'Via Roma 1');
                """);
        }

        await using (var db = database.Context()) await db.Database.MigrateAsync();
        await using (var db = database.Context())
        {
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.All(await db.ReceiptRevisions.IgnoreQueryFilters().AsNoTracking().ToListAsync(),
                row => Assert.Equal((null, null), (row.PrintedMerchantKey, row.PrintedMerchantKeyVersion)));
        }

        int first;
        await using (var db = database.Context()) first = await PrintedMerchantKeyBackfill.RunAsync(db, default);
        Assert.Equal(4, first);
        await using (var db = database.Context())
        {
            var rows = await db.ReceiptRevisions.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(row => row.Id);
            Assert.Equal("pmk1:MARKET UPGRADE|VIA ROMA 1|20100", rows[C(21)].PrintedMerchantKey);
            Assert.Equal("pmk1:MARKET UPGRADE|VIA ROMA 1|00100", rows[C(22)].PrintedMerchantKey);
            Assert.Equal("pmk1:MARKET UPGRADE|VIA ROMA 1|MI", rows[C(23)].PrintedMerchantKey);
            Assert.Null(rows[C(24)].PrintedMerchantKey);
            Assert.All(rows.Values, row => Assert.Equal(PrintedMerchantKey.Version, row.PrintedMerchantKeyVersion));
            // R8-L1: the opaque handle is written with its key (workspace-scoped, 22 base64url characters); no key, no handle.
            Assert.All(rows.Values, row => Assert.Equal(PrintedMerchantKey.Handle(C(2), row.PrintedMerchantKey), row.PrintedMerchantHandle));
            Assert.Null(rows[C(24)].PrintedMerchantHandle);
            Assert.True(PrintedMerchantKey.IsHandle(rows[C(21)].PrintedMerchantHandle));
            Assert.NotEqual(rows[C(21)].PrintedMerchantHandle, PrintedMerchantKey.Handle(C(3), rows[C(21)].PrintedMerchantKey));
            // The printed text is never rewritten.
            Assert.Equal("V. Roma n. 1 - 00100 Roma", rows[C(22)].MerchantAddress);
        }

        // Idempotent: every revision is at the current version, nothing is visited again.
        await using (var db = database.Context()) Assert.Equal(0, await PrintedMerchantKeyBackfill.RunAsync(db, default));

        // Still immutable: the content cannot change, and key or handle cannot be rewritten within their version.
        await using (var db = database.Context())
        {
            async Task RefusedAsync(FormattableString sql)
            {
                var refused = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(sql));
                Assert.Equal("ck_receipt_revision_immutable", refused.ConstraintName);
            }
            await RefusedAsync($"UPDATE personal.receipt_revisions SET merchant_name = 'Other' WHERE id = {C(21)}");
            await RefusedAsync($"UPDATE personal.receipt_revisions SET printed_merchant_key = 'pmk1:OTHER||' WHERE id = {C(21)}");
            await RefusedAsync($"UPDATE personal.receipt_revisions SET printed_merchant_handle = 'AAAAAAAAAAAAAAAAAAAAAA' WHERE id = {C(21)}");
            await RefusedAsync($"UPDATE personal.receipt_revisions SET printed_merchant_key = 'pmk2:X||', printed_merchant_handle = 'BBBBBBBBBBBBBBBBBBBBBB', printed_merchant_key_version = 'pmk2', declared_total = 2 WHERE id = {C(21)}");

            // R7-L2: a strictly higher version may rewrite key and handle together, once; never back to an older version.
            Assert.Equal(1, await db.Database.ExecuteSqlAsync(
                $"UPDATE personal.receipt_revisions SET printed_merchant_key = 'pmk2:X||', printed_merchant_handle = 'BBBBBBBBBBBBBBBBBBBBBB', printed_merchant_key_version = 'pmk2' WHERE id = {C(21)}"));
            await RefusedAsync($"UPDATE personal.receipt_revisions SET printed_merchant_key = 'pmk2:Y||', printed_merchant_handle = 'CCCCCCCCCCCCCCCCCCCCCC' WHERE id = {C(21)}");
            await RefusedAsync($"UPDATE personal.receipt_revisions SET printed_merchant_key = 'pmk1:MARKET UPGRADE|VIA ROMA 1|20100', printed_merchant_handle = 'DDDDDDDDDDDDDDDDDDDDDD', printed_merchant_key_version = 'pmk1' WHERE id = {C(21)}");
            await RefusedAsync($"UPDATE personal.receipt_revisions SET printed_merchant_key_version = NULL WHERE id = {C(21)}");
            await RefusedAsync($"UPDATE personal.receipt_revisions SET printed_merchant_key = 'pmk3:Z||', printed_merchant_handle = 'EEEEEEEEEEEEEEEEEEEEEE', printed_merchant_key_version = 'pmkX' WHERE id = {C(21)}");
        }
        // A row of a newer version than the code's is never downgraded by the backfill.
        await using (var db = database.Context()) Assert.Equal(0, await PrintedMerchantKeyBackfill.RunAsync(db, default));
        await using (var db = database.Context())
        {
            var upgradedId = C(21);
            var upgraded = await db.ReceiptRevisions.IgnoreQueryFilters().AsNoTracking().SingleAsync(row => row.Id == upgradedId);
            Assert.Equal(("pmk2:X||", "BBBBBBBBBBBBBBBBBBBBBB", "pmk2"), (upgraded.PrintedMerchantKey, upgraded.PrintedMerchantHandle, upgraded.PrintedMerchantKeyVersion));
            // Key and handle exist together, and a handle has the opaque shape.
            var orphan = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync($"""
                INSERT INTO personal.receipts (id, workspace_id, created_at, status, version) VALUES ({C(15)}, {C(2)}, now(), 'Unpublished', 1);
                INSERT INTO personal.receipt_revisions (id, workspace_id, receipt_id, revision_number, published_by_user_id, published_at,
                    purchase_date, currency, declared_total, computed_due, reconciliation_status, merchant_name, printed_merchant_key, printed_merchant_key_version)
                VALUES ({C(25)}, {C(2)}, {C(15)}, 1, {C(1)}, now(), DATE '2024-01-02', 'EUR', 1, 1, 'Reconciled', 'Market', 'pmk1:MARKET||', 'pmk1');
                """));
            Assert.Equal("ck_receipt_revisions_printed_merchant_handle", orphan.ConstraintName);
        }
    }

    /// <summary>
    /// Databases already migrated to <c>X4PrintedMerchantKey</c> (keys written, no handle column): the migration fills the handle in
    /// SQL with the same formula as <see cref="PrintedMerchantKey.Handle"/>, so the backfill has nothing left to do.
    /// </summary>
    [PostgresFact]
    public async Task Keys_written_before_the_handle_existed_get_the_same_handle_in_sql()
    {
        await using var database = await IsolatedAsync();
        await using (var db = database.Context())
            await db.GetService<IMigrator>().MigrateAsync("20261203042212_X4PrintedMerchantKey");

        Guid C(int n) => new($"00000000-0000-0000-0000-0000000000{n:00}");
        var rowsToKey = new (Guid Revision, Guid Receipt, string? Key)[]
        {
            (C(21), C(11), PrintedMerchantKey.Of("Market Handle", "Via Roma 1, 20100 Milano")),
            (C(22), C(12), PrintedMerchantKey.Of("Caffè Ünico & Co.", "Piazza Dante 3 MI")),
            (C(23), C(13), null)
        };
        await using (var db = database.Context())
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO personal.asp_net_users (id, user_name, normalized_user_name, email, normalized_email, email_confirmed,
                    is_active, lockout_enabled, phone_number_confirmed, two_factor_enabled, access_failed_count)
                VALUES ({C(1)}, 'handle', 'HANDLE', 'handle@pmk.invalid', 'HANDLE@PMK.INVALID', TRUE, TRUE, FALSE, FALSE, FALSE, 0);
                INSERT INTO personal.workspaces (id, name, is_active) VALUES ({C(2)}, 'Synthetic handle workspace', TRUE);
                INSERT INTO personal.workspace_accesses (workspace_id, user_id, is_active) VALUES ({C(2)}, {C(1)}, TRUE);
                INSERT INTO personal.receipts (id, workspace_id, created_at, status, version) VALUES
                    ({C(11)}, {C(2)}, now(), 'Unpublished', 1), ({C(12)}, {C(2)}, now(), 'Unpublished', 1), ({C(13)}, {C(2)}, now(), 'Unpublished', 1);
                """);
            foreach (var (id, receipt, key) in rowsToKey)
            {
                // As X4PrintedMerchantKey's backfill left them: key and version, written once over the published row.
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO personal.receipt_revisions (id, workspace_id, receipt_id, revision_number, published_by_user_id, published_at,
                        purchase_date, currency, declared_total, computed_due, reconciliation_status, merchant_name, merchant_address)
                    VALUES ({id}, {C(2)}, {receipt}, 1, {C(1)}, now(), DATE '2024-01-02', 'EUR', 1, 1, 'Reconciled', 'Synthetic', 'Synthetic');
                    UPDATE personal.receipt_revisions SET printed_merchant_key = {key}, printed_merchant_key_version = 'pmk1' WHERE id = {id};
                    """);
            }
        }

        // A store whose keys are already current (written after X4Retailers): only the new search column is missing.
        var address = AddressNormalizer.Normalize("Via Cerca 9");
        var storeId = C(6);
        await using (var db = database.Context())
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO catalog.retail_chains (id, canonical_name, normalized_name, country, aliases, status)
                    VALUES ({C(5)}, 'Catena Cerca', 'CATENA CERCA', 'IT', ARRAY[]::text[], 'Verified');
                INSERT INTO catalog.stores (id, chain_id, address, normalized_address, address_normalizer_version, city, postal_code, country, is_verified, status)
                    VALUES ({C(6)}, {C(5)}, 'Via Cerca 9', {address}, {AddressNormalizer.Version}, 'Roma', '00100', 'IT', TRUE, 'Verified');
                """);

        await using (var db = database.Context()) await db.Database.MigrateAsync();
        await using (var db = database.Context())
            Assert.Null((await db.Stores.AsNoTracking().SingleAsync(row => row.Id == storeId)).SearchText);
        // R8-L4: the retailer backfill fills the missing search column once (no key recomputed, nothing audited as a key change).
        await using (var db = database.Context())
        {
            var report = await RetailerKeyBackfill.RunAsync(db, default);
            Assert.Equal((0, 0, 0, 1), (report.Chains, report.LegalEntities, report.Stores, report.SearchTexts));
        }
        await using (var db = database.Context())
        {
            var filled = await db.Stores.AsNoTracking().SingleAsync(row => row.Id == storeId);
            Assert.Equal((StoreSearchText.Of(address, "Roma", "00100", null), StoreSearchText.Version), (filled.SearchText, filled.SearchTextVersion));
            Assert.Equal(0, (await RetailerKeyBackfill.RunAsync(db, default)).SearchTexts);
        }
        // B3 N2: a row computed by another version of the search rule (here a stale text) is recomputed once, then left alone.
        await using (var db = database.Context())
            await db.Database.ExecuteSqlAsync(
                $"UPDATE catalog.stores SET search_text = 'STALE', search_text_version = 'search-v0/address-norm-v1' WHERE id = {storeId}");
        await using (var db = database.Context())
        {
            var report = await RetailerKeyBackfill.RunAsync(db, default);
            Assert.Equal((0, 0, 0, 1), (report.Chains, report.LegalEntities, report.Stores, report.SearchTexts));
        }
        await using (var db = database.Context())
        {
            var refreshed = await db.Stores.AsNoTracking().SingleAsync(row => row.Id == storeId);
            Assert.Equal((StoreSearchText.Of(address, "Roma", "00100", null), StoreSearchText.Version), (refreshed.SearchText, refreshed.SearchTextVersion));
            Assert.Equal(0, (await RetailerKeyBackfill.RunAsync(db, default)).SearchTexts);
        }
        await using (var db = database.Context())
        {
            var rows = await db.ReceiptRevisions.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(row => row.Id);
            foreach (var (id, _, key) in rowsToKey)
                Assert.Equal((key, PrintedMerchantKey.Handle(C(2), key)), (rows[id].PrintedMerchantKey, rows[id].PrintedMerchantHandle));
            Assert.NotNull(rows[C(22)].PrintedMerchantHandle);
        }
        await using (var db = database.Context()) Assert.Equal(0, await PrintedMerchantKeyBackfill.RunAsync(db, default));
    }

    [PostgresFact]
    public async Task A_fresh_database_migrates_and_the_backfill_has_nothing_to_do()
    {
        await using var database = await IsolatedAsync();
        await using (var db = database.Context()) await db.Database.MigrateAsync();
        await using (var db = database.Context()) Assert.Equal(0, await PrintedMerchantKeyBackfill.RunAsync(db, default));
    }

    [Fact]
    public void The_key_separates_postal_codes_and_provinces_and_ignores_printing_noise()
    {
        Assert.Equal(PrintedMerchantKey.Of("Market Upgrade", "Via Roma 1, 20100 Milano MI"),
            PrintedMerchantKey.Of(" market-upgrade ", "VIA ROMA N. 1 20100 MILANO"));
        Assert.NotEqual(PrintedMerchantKey.Of("Market Upgrade", "Via Roma 1, 20100 Milano"),
            PrintedMerchantKey.Of("Market Upgrade", "Via Roma 1, 20121 Milano"));
        Assert.NotEqual(PrintedMerchantKey.Of("Market Upgrade", "Via Roma 1 MI"), PrintedMerchantKey.Of("Market Upgrade", "Via Roma 1 TO"));
        Assert.Equal("pmk1:MARKET UPGRADE||", PrintedMerchantKey.Of("Market Upgrade", null));
        Assert.Null(PrintedMerchantKey.Of("  ", "Via Roma 1"));
        Assert.True(PrintedMerchantKey.IsCurrent(PrintedMerchantKey.Of("Market Upgrade", "Via Roma 1")));
        Assert.False(PrintedMerchantKey.IsCurrent("pmk0:MARKET UPGRADE||"));
        Assert.False(PrintedMerchantKey.IsCurrent("pmk1:A\u0001||"));
        Assert.Equal("20100", AddressNormalizer.Locality("Via Roma 1, 20100 Milano MI"));
        Assert.Equal("MI", AddressNormalizer.Locality("Via Roma 1 MI"));
        Assert.Null(AddressNormalizer.Locality("Via del Re"));
    }

    private static Task<IsolatedDatabase> IsolatedAsync()
    {
        var configured = Environment.GetEnvironmentVariable(IdentityDatabase.ConnectionVariable)!;
        var builder = new NpgsqlConnectionStringBuilder(configured);
        builder.Database = $"{builder.Database ?? "bbasket_test"}_k{Guid.NewGuid():N}";
        return Task.FromResult(new IsolatedDatabase(builder.ConnectionString));
    }

    private sealed class IsolatedDatabase(string connection) : IAsyncDisposable
    {
        public BasketDbContext Context() => new(new DbContextOptionsBuilder<BasketDbContext>().UseNpgsql(connection, postgres =>
            postgres.SetPostgresVersion(18, 0).MigrationsHistoryTable("__ef_migrations_history", "public")).Options);

        public async ValueTask DisposeAsync()
        {
            NpgsqlConnection.ClearAllPools();
            await using var cleanup = Context();
            await cleanup.Database.EnsureDeletedAsync();
        }
    }
}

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
            // The printed text is never rewritten.
            Assert.Equal("V. Roma n. 1 - 00100 Roma", rows[C(22)].MerchantAddress);
        }

        // Idempotent: every revision is at the current version, nothing is visited again.
        await using (var db = database.Context()) Assert.Equal(0, await PrintedMerchantKeyBackfill.RunAsync(db, default));

        // Still immutable: the content cannot change, and the key cannot be rewritten within its version.
        await using (var db = database.Context())
        {
            var content = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(
                $"UPDATE personal.receipt_revisions SET merchant_name = 'Other' WHERE id = {C(21)}"));
            Assert.Equal("ck_receipt_revision_immutable", content.ConstraintName);
            var rekey = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(
                $"UPDATE personal.receipt_revisions SET printed_merchant_key = 'pmk1:OTHER||' WHERE id = {C(21)}"));
            Assert.Equal("ck_receipt_revision_immutable", rekey.ConstraintName);
            var both = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(
                $"UPDATE personal.receipt_revisions SET printed_merchant_key = 'pmk2:X||', printed_merchant_key_version = 'pmk2', declared_total = 2 WHERE id = {C(21)}"));
            Assert.Equal("ck_receipt_revision_immutable", both.ConstraintName);
        }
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

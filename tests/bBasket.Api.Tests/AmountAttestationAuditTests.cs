using System.Collections.Concurrent;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// Collects the structured log events of the owner's amount attestation (ADR-36, event 3601) of the host under test, with their
/// named state values, so a test can assert which fields are logged (ids and time only).
/// </summary>
internal sealed class AttestationLogCapture : ILoggerProvider
{
    internal sealed record Entry(string Message, IReadOnlyDictionary<string, string> State);

    private readonly ConcurrentQueue<Entry> entries = new();

    public ILogger CreateLogger(string categoryName) => new Capture(entries);

    /// <summary>The attestation events of one receipt.</summary>
    internal Entry[] For(Guid receipt)
        => entries.Where(entry => entry.State.TryGetValue("ReceiptId", out var id) && id == receipt.ToString()).ToArray();

    public void Dispose()
    {
    }

    private sealed class Capture(ConcurrentQueue<Entry> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (eventId.Id != 3601 || state is not IReadOnlyList<KeyValuePair<string, object?>> values) return;
            entries.Enqueue(new Entry(formatter(state, exception),
                values.ToDictionary(pair => pair.Key, pair => pair.Value?.ToString() ?? string.Empty)));
        }
    }
}

/// <summary>
/// AttestationAudit upgrade path: a scratch database migrated to the previous head (<c>EvExtractionDiagnostics</c>) has no audit
/// table; the migration adds exactly the table, its keys, checks, indexes and the append-only trigger; reverting drops it again.
/// Isolated throw-away database; no rows needed (the migration is additive).
/// </summary>
public sealed class AttestationAuditMigrationTests
{
    private const string Previous = "20261204120630_EvExtractionDiagnostics";
    private const string Table = "receipt_amount_attestation_audit";

    [PostgresFact]
    public async Task The_migration_adds_only_the_audit_table_on_top_of_the_previous_head_and_reverts_cleanly()
    {
        var configured = Environment.GetEnvironmentVariable(IdentityDatabase.ConnectionVariable)!;
        var builder = new Npgsql.NpgsqlConnectionStringBuilder(configured);
        builder.Database = $"{builder.Database ?? "bbasket_test"}_a{Guid.NewGuid():N}";
        var connection = builder.ConnectionString;
        BasketDbContext Context() => new(new DbContextOptionsBuilder<BasketDbContext>().UseNpgsql(connection, postgres =>
            postgres.SetPostgresVersion(18, 0).MigrationsHistoryTable("__ef_migrations_history", "public")).Options);
        string[] tablesBefore;
        try
        {
            await using (var db = Context())
            {
                await db.GetService<IMigrator>().MigrateAsync(Previous);
                Assert.Empty(await Names(db, "SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_name = 'receipt_amount_attestation_audit'"));
                // Later migrations (AiReasoningTelemetry columns, GeoPageGeometry table, GeoPageSpacePin column) change other objects
                // only: the audit table is still the one change this migration makes.
                Assert.Equal(["20261205011424_AttestationAudit", "20261207015450_AiReasoningTelemetry", "20261207063741_GeoPageGeometry",
                    "20261207081126_GeoPageSpacePin"], await db.Database.GetPendingMigrationsAsync());
                tablesBefore = await AllTables(db);
            }

            await using (var db = Context()) await db.Database.MigrateAsync();
            await using (var db = Context())
            {
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());
                Assert.Equal(
                [
                    "actor_id:uuid:NO", "created_at:timestamp with time zone:NO", "decision:character varying:NO", "draft_id:uuid:NO",
                    "draft_version:bigint:NO", "id:uuid:NO", "line_identity_id:uuid:NO", "receipt_id:uuid:NO", "revision_id:uuid:YES",
                    "workspace_id:uuid:NO"
                ], await Names(db, $"""
                    SELECT column_name || ':' || data_type || ':' || is_nullable AS "Value" FROM information_schema.columns
                    WHERE table_schema = 'personal' AND table_name = '{Table}' ORDER BY column_name COLLATE "C"
                    """));
                Assert.Equal(
                [
                    "PK_receipt_amount_attestation_audit:p", "ck_receipt_amount_attestation_audit_decision:c",
                    "ck_receipt_amount_attestation_audit_version:c", "fk_receipt_amount_attestation_audit_actor:f",
                    "fk_receipt_amount_attestation_audit_draft:f", "fk_receipt_amount_attestation_audit_revision:f"
                ], await Names(db, $"""
                    SELECT conname || ':' || contype::text AS "Value" FROM pg_constraint
                    WHERE conrelid = 'personal.{Table}'::regclass AND contype <> 'n' ORDER BY conname COLLATE "C"
                    """));
                // Primary key, the unique one-row-per-draft-version index and the two foreign-key indexes (actor, revision).
                Assert.Equal(4, (await Names(db, $"""
                    SELECT indexname AS "Value" FROM pg_indexes WHERE schemaname = 'personal' AND tablename = '{Table}'
                    """)).Length);
                Assert.Equal(["ck_receipt_amount_attestation_audit_immutable"], await Names(db, $"""
                    SELECT tgname AS "Value" FROM pg_trigger WHERE tgrelid = 'personal.{Table}'::regclass AND NOT tgisinternal
                    """));
                // Nothing else changed: the new table is the only difference between the two heads (besides the later GeoPageGeometry
                // table, covered by its own migration test).
                Assert.Equal([$"personal.{Table}"], (await AllTables(db)).Except(tablesBefore)
                    .Except(["personal.receipt_page_geometries"]).ToArray());
                Assert.Empty(tablesBefore.Except(await AllTables(db)));
            }

            await using (var db = Context())
            {
                await db.GetService<IMigrator>().MigrateAsync(Previous);
                Assert.Equal(tablesBefore, await AllTables(db));
            }
        }
        finally
        {
            Npgsql.NpgsqlConnection.ClearAllPools();
            await using var cleanup = Context();
            await cleanup.Database.EnsureDeletedAsync();
        }
    }

    private static Task<string[]> AllTables(BasketDbContext db) => Names(db, """
        SELECT table_schema || '.' || table_name AS "Value" FROM information_schema.tables
        WHERE table_schema NOT IN ('pg_catalog', 'information_schema') ORDER BY table_schema COLLATE "C", table_name COLLATE "C"
        """);

    private static async Task<string[]> Names(BasketDbContext db, string sql)
        => await db.Database.SqlQueryRaw<string>(sql).ToArrayAsync();
}

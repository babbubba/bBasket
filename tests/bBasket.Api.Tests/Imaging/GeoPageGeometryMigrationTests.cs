using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace bBasket.Api.Tests.Imaging;

/// <summary>
/// GeoPageGeometry upgrade path (G4, ADR-37): on top of the previous head the migration adds exactly the page geometry table,
/// its checks and indexes, nothing else (GeoPageSpacePin, G4c, then adds one nullable jsonb column to the jobs); the checks reject an Applied row without its normalized derivative and a fallback row
/// without a reason; reverting drops the table again. Isolated throw-away database.
/// </summary>
public sealed class GeoPageGeometryMigrationTests
{
    private const string Previous = "20261207015450_AiReasoningTelemetry";
    private const string Table = "receipt_page_geometries";

    [PostgresFact]
    public async Task The_migration_adds_only_the_page_geometry_table_and_reverts_cleanly()
    {
        var builder = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(IdentityDatabase.ConnectionVariable)!);
        builder.Database = $"{builder.Database ?? "bbasket_test"}_g{Guid.NewGuid():N}";
        var connection = builder.ConnectionString;
        BasketDbContext Context() => new(new DbContextOptionsBuilder<BasketDbContext>().UseNpgsql(connection, postgres =>
            postgres.SetPostgresVersion(18, 0).MigrationsHistoryTable("__ef_migrations_history", "public")).Options);
        try
        {
            string[] before;
            await using (var db = Context())
            {
                await db.GetService<IMigrator>().MigrateAsync(Previous);
                Assert.Equal(["20261207063741_GeoPageGeometry", "20261207081126_GeoPageSpacePin"],
                    await db.Database.GetPendingMigrationsAsync());
                before = await AllTables(db);
            }

            await using (var db = Context()) await db.Database.MigrateAsync();
            await using (var db = Context())
            {
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());
                Assert.Equal([$"personal.{Table}"], (await AllTables(db)).Except(before).ToArray());
                // GeoPageSpacePin (G4c): one nullable jsonb column on the jobs, nothing else.
                Assert.Equal(["page_space_json:jsonb:YES"], await Names(db, """
                    SELECT column_name || ':' || data_type || ':' || is_nullable AS "Value" FROM information_schema.columns
                    WHERE table_schema = 'processing' AND table_name = 'jobs' AND column_name = 'page_space_json'
                    """));
                Assert.Empty(before.Except(await AllTables(db)));
                // Everything new is nullable except identity, ownership, outcome and the analysed derivative.
                Assert.Equal(
                [
                    "created_at:timestamp with time zone:NO", "derivative_height:integer:NO", "derivative_width:integer:NO",
                    "derived_sha256:character varying:NO", "details_json:jsonb:NO", "geometry_version:character varying:NO", "id:uuid:NO",
                    "normalized_bytes:bigint:YES", "normalized_height:integer:YES", "normalized_key:uuid:YES",
                    "normalized_sha256:character varying:YES", "normalized_width:integer:YES", "reason:character varying:YES",
                    "row_detector_version:character varying:YES", "rows_json:jsonb:YES", "status:character varying:NO",
                    "to_derivative:ARRAY:YES", "to_normalized:ARRAY:YES", "workspace_id:uuid:NO"
                ], await Names(db, $"""
                    SELECT column_name || ':' || data_type || ':' || is_nullable AS "Value" FROM information_schema.columns
                    WHERE table_schema = 'personal' AND table_name = '{Table}' ORDER BY column_name COLLATE "C"
                    """));
                Assert.Equal(
                [
                    "PK_receipt_page_geometries:p", "ck_receipt_page_geometry_applied:c", "ck_receipt_page_geometry_size:c",
                    "ck_receipt_page_geometry_status:c"
                ], await Names(db, $"""
                    SELECT conname || ':' || contype::text AS "Value" FROM pg_constraint
                    WHERE conrelid = 'personal.{Table}'::regclass AND contype <> 'n' ORDER BY conname COLLATE "C"
                    """));
                // Primary key, one geometry per derivative and version in a workspace, one row per normalized object.
                Assert.Equal(3, (await Names(db, $"""
                    SELECT indexname AS "Value" FROM pg_indexes WHERE schemaname = 'personal' AND tablename = '{Table}'
                    """)).Length);

                var workspace = Guid.NewGuid();
                async Task<bool> Accepted(string values)
                {
                    try
                    {
                        // Test-controlled literals only (no input): a constant check per call.
                        var sql = $"""
                            INSERT INTO personal.{Table} (id, workspace_id, derived_sha256, geometry_version, status, reason,
                                derivative_width, derivative_height, normalized_key, normalized_sha256, normalized_bytes, normalized_width,
                                normalized_height, to_normalized, to_derivative, details_json, created_at)
                            VALUES (gen_random_uuid(), '{workspace}', md5(random()::text), 'geometry-v1', {values}, '[]', now())
                            """;
                        await db.Database.ExecuteSqlRawAsync(sql);
                        return true;
                    }
                    catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.CheckViolation)
                    {
                        return false;
                    }
                }
                const string matrix = "ARRAY[1,0,0,0,1,0,0,0,1]::double precision[]";
                Assert.True(await Accepted($"'Applied', NULL, 1080, 1920, gen_random_uuid(), 'h', 10, 500, 2000, {matrix}, {matrix}"));
                Assert.True(await Accepted("'Skipped', 'not_needed', 1080, 1920, NULL, NULL, NULL, NULL, NULL, NULL, NULL"));
                Assert.False(await Accepted($"'Applied', NULL, 1080, 1920, NULL, NULL, NULL, NULL, NULL, {matrix}, {matrix}"));
                Assert.False(await Accepted("'Rejected', NULL, 1080, 1920, NULL, NULL, NULL, NULL, NULL, NULL, NULL"));
                Assert.False(await Accepted($"'Applied', NULL, 1080, 1920, gen_random_uuid(), 'h', 10, 500, 2000, ARRAY[1,0]::double precision[], {matrix}"));
                Assert.False(await Accepted("'Unknown', 'x', 1080, 1920, NULL, NULL, NULL, NULL, NULL, NULL, NULL"));
            }

            await using (var db = Context())
            {
                await db.GetService<IMigrator>().MigrateAsync(Previous);
                Assert.Equal(before, await AllTables(db));
                Assert.Empty(await Names(db, """
                    SELECT column_name AS "Value" FROM information_schema.columns
                    WHERE table_schema = 'processing' AND table_name = 'jobs' AND column_name = 'page_space_json'
                    """));
            }
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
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

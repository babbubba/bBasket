using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OrAiUsageLedger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_usage_budget",
                schema: "processing",
                columns: table => new
                {
                    id = table.Column<short>(type: "smallint", nullable: false),
                    limit_usd = table.Column<decimal>(type: "numeric(28,12)", nullable: false),
                    warn_percent = table.Column<int>(type: "integer", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_usage_budget", x => x.id);
                    table.CheckConstraint("ck_ai_usage_budget", "id = 1 AND limit_usd >= 0 AND warn_percent BETWEEN 1 AND 100");
                });

            migrationBuilder.CreateTable(
                name: "ai_usage_calls",
                schema: "processing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation_kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: true),
                    attempt = table.Column<int>(type: "integer", nullable: true),
                    execution_generation = table.Column<long>(type: "bigint", nullable: true),
                    call_ordinal = table.Column<int>(type: "integer", nullable: true),
                    configuration_revision = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    contract_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    specialist = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    provider = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    requested_model = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    actual_model = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    upstream_provider = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    external_generation_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    input_tokens = table.Column<long>(type: "bigint", nullable: true),
                    output_tokens = table.Column<long>(type: "bigint", nullable: true),
                    total_tokens = table.Column<long>(type: "bigint", nullable: true),
                    reasoning_tokens = table.Column<long>(type: "bigint", nullable: true),
                    cached_tokens = table.Column<long>(type: "bigint", nullable: true),
                    cache_write_tokens = table.Column<long>(type: "bigint", nullable: true),
                    cost_usd = table.Column<decimal>(type: "numeric(28,12)", nullable: true),
                    cost_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    provider_outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    validation_outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    finish_reason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    error_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    metered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    latency_ms = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_usage_calls", x => x.id);
                    table.CheckConstraint("ck_ai_usage_calls_cost", "cost_usd IS NULL OR cost_usd >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "ix_ai_usage_calls_model",
                schema: "processing",
                table: "ai_usage_calls",
                columns: new[] { "provider", "actual_model", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_ai_usage_calls_operation",
                schema: "processing",
                table: "ai_usage_calls",
                columns: new[] { "operation_kind", "operation_id" });

            migrationBuilder.CreateIndex(
                name: "ix_ai_usage_calls_specialist",
                schema: "processing",
                table: "ai_usage_calls",
                columns: new[] { "specialist", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_ai_usage_calls_started",
                schema: "processing",
                table: "ai_usage_calls",
                column: "started_at");

            migrationBuilder.CreateIndex(
                name: "ux_ai_usage_calls_generation",
                schema: "processing",
                table: "ai_usage_calls",
                columns: new[] { "provider", "external_generation_id" },
                unique: true,
                filter: "external_generation_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_usage_budget",
                schema: "processing");

            migrationBuilder.DropTable(
                name: "ai_usage_calls",
                schema: "processing");
        }
    }
}

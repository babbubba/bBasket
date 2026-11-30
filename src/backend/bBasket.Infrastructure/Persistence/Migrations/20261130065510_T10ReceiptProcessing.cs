using System;
using bBasket.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T10ReceiptProcessing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(name: "quartz");
            migrationBuilder.Sql(QuartzStoreSchema.Install481());

            migrationBuilder.EnsureSchema(
                name: "processing");

            migrationBuilder.CreateTable(
                name: "jobs",
                schema: "processing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_version = table.Column<long>(type: "bigint", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    configuration_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    attempt = table.Column<int>(type: "integer", nullable: false),
                    dispatch_generation = table.Column<long>(type: "bigint", nullable: false),
                    execution_generation = table.Column<long>(type: "bigint", nullable: false),
                    call_budget = table.Column<int>(type: "integer", nullable: false),
                    calls_used = table.Column<int>(type: "integer", nullable: false),
                    checkpoint = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    last_error = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    deadline_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_jobs", x => x.id);
                    table.CheckConstraint("ck_processing_jobs_counters", "attempt BETWEEN 1 AND 3 AND draft_version > 0 AND dispatch_generation > 0 AND execution_generation >= 0 AND calls_used BETWEEN 0 AND call_budget AND call_budget BETWEEN 1 AND 8");
                    table.CheckConstraint("ck_processing_jobs_due", "(status IN ('Queued', 'RetryScheduled') AND next_attempt_at IS NOT NULL)\nOR (status IN ('Running', 'Succeeded', 'Failed', 'Cancelled') AND next_attempt_at IS NULL)");
                    table.ForeignKey(
                        name: "fk_processing_jobs_actor",
                        columns: x => new { x.workspace_id, x.requested_by_user_id },
                        principalSchema: "personal",
                        principalTable: "workspace_accesses",
                        principalColumns: new[] { "workspace_id", "user_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_processing_jobs_draft",
                        columns: x => new { x.workspace_id, x.receipt_id, x.draft_id },
                        principalSchema: "personal",
                        principalTable: "receipt_drafts",
                        principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_jobs_status_next_attempt_at_id",
                schema: "processing",
                table: "jobs",
                columns: new[] { "status", "next_attempt_at", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_jobs_workspace_id_requested_by_user_id",
                schema: "processing",
                table: "jobs",
                columns: new[] { "workspace_id", "requested_by_user_id" });

            migrationBuilder.CreateIndex(
                name: "ux_processing_job_draft_version",
                schema: "processing",
                table: "jobs",
                columns: new[] { "workspace_id", "receipt_id", "draft_id", "draft_version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "jobs",
                schema: "processing");

            migrationBuilder.Sql(QuartzStoreSchema.Uninstall481);
        }
    }
}

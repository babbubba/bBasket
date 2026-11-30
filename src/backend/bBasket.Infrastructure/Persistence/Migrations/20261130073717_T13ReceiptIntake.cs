using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T13ReceiptIntake : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "fiscal_fingerprint",
                schema: "personal",
                table: "receipt_revisions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "manual_description",
                schema: "personal",
                table: "receipt_line_versions",
                type: "character varying(400)",
                maxLength: 400,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "manual_line_amount",
                schema: "personal",
                table: "receipt_line_versions",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "manual_source_fragment_id",
                schema: "personal",
                table: "receipt_line_versions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "manual_unit_price",
                schema: "personal",
                table: "receipt_line_versions",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "fiscal_fingerprint",
                schema: "personal",
                table: "receipt_drafts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "receipt_duplicate_audit",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_version = table.Column<long>(type: "bigint", nullable: false),
                    candidate_receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    resolution = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    reason = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    pages_merged = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_duplicate_audit", x => x.id);
                    table.CheckConstraint("ck_receipt_duplicate_audit_pages", "pages_merged >= 0");
                    table.CheckConstraint("ck_receipt_duplicate_audit_reason", "btrim(reason) <> '' AND draft_version > 0");
                    table.CheckConstraint("ck_receipt_duplicate_audit_targets", "receipt_id <> candidate_receipt_id");
                    table.ForeignKey(
                        name: "fk_receipt_duplicate_audit_actor",
                        columns: x => new { x.workspace_id, x.actor_id },
                        principalSchema: "personal",
                        principalTable: "workspace_accesses",
                        principalColumns: new[] { "workspace_id", "user_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_receipt_duplicate_audit_candidate",
                        columns: x => new { x.workspace_id, x.candidate_receipt_id },
                        principalSchema: "personal",
                        principalTable: "receipts",
                        principalColumns: new[] { "workspace_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_receipt_duplicate_audit_draft",
                        columns: x => new { x.workspace_id, x.receipt_id, x.draft_id },
                        principalSchema: "personal",
                        principalTable: "receipt_drafts",
                        principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "receipt_operations",
                schema: "personal",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    key_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    payload_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    result_json = table.Column<string>(type: "jsonb", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_operations", x => new { x.workspace_id, x.actor_id, x.operation, x.key_hash });
                    table.ForeignKey(
                        name: "FK_receipt_operations_workspace_accesses_workspace_id_actor_id",
                        columns: x => new { x.workspace_id, x.actor_id },
                        principalSchema: "personal",
                        principalTable: "workspace_accesses",
                        principalColumns: new[] { "workspace_id", "user_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_revisions_workspace_id_fiscal_fingerprint",
                schema: "personal",
                table: "receipt_revisions",
                columns: new[] { "workspace_id", "fiscal_fingerprint" },
                filter: "fiscal_fingerprint IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_receipt_line_versions_workspace_id_receipt_id_snapshot_id_i~",
                schema: "personal",
                table: "receipt_line_versions",
                columns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "manual_source_fragment_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_drafts_workspace_id_fiscal_fingerprint",
                schema: "personal",
                table: "receipt_drafts",
                columns: new[] { "workspace_id", "fiscal_fingerprint" },
                filter: "fiscal_fingerprint IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_receipt_duplicate_audit_workspace_id_actor_id",
                schema: "personal",
                table: "receipt_duplicate_audit",
                columns: new[] { "workspace_id", "actor_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_duplicate_audit_workspace_id_candidate_receipt_id",
                schema: "personal",
                table: "receipt_duplicate_audit",
                columns: new[] { "workspace_id", "candidate_receipt_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_duplicate_audit_workspace_id_receipt_id_draft_id_dr~",
                schema: "personal",
                table: "receipt_duplicate_audit",
                columns: new[] { "workspace_id", "receipt_id", "draft_id", "draft_version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_receipt_operations_expires_at",
                schema: "personal",
                table: "receipt_operations",
                column: "expires_at");

            migrationBuilder.AddForeignKey(
                name: "fk_receipt_line_manual_source",
                schema: "personal",
                table: "receipt_line_versions",
                columns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "manual_source_fragment_id" },
                principalSchema: "personal",
                principalTable: "raw_printed_fragments",
                principalColumns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                CREATE TRIGGER ck_receipt_duplicate_audit_immutable
                BEFORE UPDATE ON personal.receipt_duplicate_audit
                FOR EACH ROW EXECUTE FUNCTION personal.reject_snapshot_update();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_receipt_line_manual_source",
                schema: "personal",
                table: "receipt_line_versions");

            migrationBuilder.DropTable(
                name: "receipt_duplicate_audit",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "receipt_operations",
                schema: "personal");

            migrationBuilder.DropIndex(
                name: "IX_receipt_revisions_workspace_id_fiscal_fingerprint",
                schema: "personal",
                table: "receipt_revisions");

            migrationBuilder.DropIndex(
                name: "IX_receipt_line_versions_workspace_id_receipt_id_snapshot_id_i~",
                schema: "personal",
                table: "receipt_line_versions");

            migrationBuilder.DropIndex(
                name: "IX_receipt_drafts_workspace_id_fiscal_fingerprint",
                schema: "personal",
                table: "receipt_drafts");

            migrationBuilder.DropColumn(
                name: "fiscal_fingerprint",
                schema: "personal",
                table: "receipt_revisions");

            migrationBuilder.DropColumn(
                name: "manual_description",
                schema: "personal",
                table: "receipt_line_versions");

            migrationBuilder.DropColumn(
                name: "manual_line_amount",
                schema: "personal",
                table: "receipt_line_versions");

            migrationBuilder.DropColumn(
                name: "manual_source_fragment_id",
                schema: "personal",
                table: "receipt_line_versions");

            migrationBuilder.DropColumn(
                name: "manual_unit_price",
                schema: "personal",
                table: "receipt_line_versions");

            migrationBuilder.DropColumn(
                name: "fiscal_fingerprint",
                schema: "personal",
                table: "receipt_drafts");
        }
    }
}

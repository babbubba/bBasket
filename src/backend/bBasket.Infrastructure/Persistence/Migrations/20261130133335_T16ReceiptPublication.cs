using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T16ReceiptPublication : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "published_from_draft_id",
                schema: "personal",
                table: "receipt_revisions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "previous_working_draft_id",
                schema: "personal",
                table: "receipt_drafts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "receipt_lifecycle_audit",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: true),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: true),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    receipt_version = table.Column<long>(type: "bigint", nullable: false),
                    draft_version = table.Column<long>(type: "bigint", nullable: true),
                    reason = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    coverage_attestation = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_lifecycle_audit", x => x.id);
                    table.CheckConstraint("ck_receipt_lifecycle_action", "action IN ('Confirmed', 'Revised', 'Reprocessed', 'DraftCancelled', 'Voided')");
                    table.CheckConstraint("ck_receipt_lifecycle_versions", "receipt_version > 0 AND (draft_version IS NULL OR draft_version > 0)");
                    table.ForeignKey(
                        name: "fk_receipt_lifecycle_actor",
                        columns: x => new { x.workspace_id, x.actor_id },
                        principalSchema: "personal",
                        principalTable: "workspace_accesses",
                        principalColumns: new[] { "workspace_id", "user_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_receipt_lifecycle_draft",
                        columns: x => new { x.workspace_id, x.receipt_id, x.draft_id },
                        principalSchema: "personal",
                        principalTable: "receipt_drafts",
                        principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_receipt_lifecycle_receipt",
                        columns: x => new { x.workspace_id, x.receipt_id },
                        principalSchema: "personal",
                        principalTable: "receipts",
                        principalColumns: new[] { "workspace_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_receipt_lifecycle_revision",
                        columns: x => new { x.workspace_id, x.receipt_id, x.revision_id },
                        principalSchema: "personal",
                        principalTable: "receipt_revisions",
                        principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_revisions_workspace_id_receipt_id_published_from_dr~",
                schema: "personal",
                table: "receipt_revisions",
                columns: new[] { "workspace_id", "receipt_id", "published_from_draft_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_drafts_workspace_id_receipt_id_previous_working_dra~",
                schema: "personal",
                table: "receipt_drafts",
                columns: new[] { "workspace_id", "receipt_id", "previous_working_draft_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_lifecycle_audit_workspace_id_actor_id",
                schema: "personal",
                table: "receipt_lifecycle_audit",
                columns: new[] { "workspace_id", "actor_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_lifecycle_audit_workspace_id_receipt_id_draft_id",
                schema: "personal",
                table: "receipt_lifecycle_audit",
                columns: new[] { "workspace_id", "receipt_id", "draft_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_lifecycle_audit_workspace_id_receipt_id_receipt_ver~",
                schema: "personal",
                table: "receipt_lifecycle_audit",
                columns: new[] { "workspace_id", "receipt_id", "receipt_version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_receipt_lifecycle_audit_workspace_id_receipt_id_revision_id",
                schema: "personal",
                table: "receipt_lifecycle_audit",
                columns: new[] { "workspace_id", "receipt_id", "revision_id" });

            migrationBuilder.AddForeignKey(
                name: "fk_receipt_draft_previous_working",
                schema: "personal",
                table: "receipt_drafts",
                columns: new[] { "workspace_id", "receipt_id", "previous_working_draft_id" },
                principalSchema: "personal",
                principalTable: "receipt_drafts",
                principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_receipt_revision_origin_draft",
                schema: "personal",
                table: "receipt_revisions",
                columns: new[] { "workspace_id", "receipt_id", "published_from_draft_id" },
                principalSchema: "personal",
                principalTable: "receipt_drafts",
                principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                CREATE TRIGGER ck_receipt_lifecycle_audit_immutable
                BEFORE UPDATE ON personal.receipt_lifecycle_audit
                FOR EACH ROW EXECUTE FUNCTION personal.reject_snapshot_update();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_receipt_draft_previous_working",
                schema: "personal",
                table: "receipt_drafts");

            migrationBuilder.DropForeignKey(
                name: "fk_receipt_revision_origin_draft",
                schema: "personal",
                table: "receipt_revisions");

            migrationBuilder.DropTable(
                name: "receipt_lifecycle_audit",
                schema: "personal");

            migrationBuilder.DropIndex(
                name: "IX_receipt_revisions_workspace_id_receipt_id_published_from_dr~",
                schema: "personal",
                table: "receipt_revisions");

            migrationBuilder.DropIndex(
                name: "IX_receipt_drafts_workspace_id_receipt_id_previous_working_dra~",
                schema: "personal",
                table: "receipt_drafts");

            migrationBuilder.DropColumn(
                name: "published_from_draft_id",
                schema: "personal",
                table: "receipt_revisions");

            migrationBuilder.DropColumn(
                name: "previous_working_draft_id",
                schema: "personal",
                table: "receipt_drafts");
        }
    }
}

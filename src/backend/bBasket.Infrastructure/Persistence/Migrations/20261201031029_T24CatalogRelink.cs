using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T24CatalogRelink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_receipt_lifecycle_action",
                schema: "personal",
                table: "receipt_lifecycle_audit");

            migrationBuilder.DropIndex(
                name: "IX_commercial_products_redirect_id",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.AddColumn<Guid>(
                name: "proposal_id",
                schema: "personal",
                table: "receipt_line_versions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "format_changed_from",
                schema: "personal",
                table: "private_alias_overrides",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "format_changed_from",
                schema: "catalog",
                table: "global_receipt_aliases",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "catalog_link_events",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    snapshot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_published = table.Column<bool>(type: "boolean", nullable: false),
                    line_identity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    proposal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    bundle_id = table.Column<Guid>(type: "uuid", nullable: true),
                    action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: true),
                    format_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_catalog_link_events", x => x.id);
                    table.CheckConstraint("ck_catalog_link_events_action", "action IN ('Linked', 'Unlinked', 'AutoLinked', 'Relinked')");
                    table.CheckConstraint("ck_catalog_link_events_reason", "btrim(reason) <> ''");
                    table.ForeignKey(
                        name: "fk_catalog_link_events_receipt",
                        columns: x => new { x.workspace_id, x.receipt_id },
                        principalSchema: "personal",
                        principalTable: "receipts",
                        principalColumns: new[] { "workspace_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_line_versions_proposal",
                schema: "personal",
                table: "receipt_line_versions",
                columns: new[] { "workspace_id", "proposal_id" },
                filter: "proposal_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_receipt_lifecycle_action",
                schema: "personal",
                table: "receipt_lifecycle_audit",
                sql: "action IN ('Confirmed', 'Revised', 'Reprocessed', 'DraftCancelled', 'Voided', 'Relinked')");

            migrationBuilder.CreateIndex(
                name: "ix_commercial_products_redirect",
                schema: "catalog",
                table: "commercial_products",
                column: "redirect_id",
                filter: "redirect_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_commercial_products_redirect",
                schema: "catalog",
                table: "commercial_products",
                sql: "redirect_id IS NULL OR (status = 'Deprecated' AND redirect_id <> id)");

            migrationBuilder.CreateIndex(
                name: "ix_catalog_link_events_bundle",
                schema: "personal",
                table: "catalog_link_events",
                columns: new[] { "workspace_id", "bundle_id", "snapshot_id", "action" });

            migrationBuilder.CreateIndex(
                name: "ix_catalog_link_events_receipt",
                schema: "personal",
                table: "catalog_link_events",
                columns: new[] { "workspace_id", "receipt_id", "created_at" });

            migrationBuilder.AddForeignKey(
                name: "fk_line_versions_proposal",
                schema: "personal",
                table: "receipt_line_versions",
                columns: new[] { "workspace_id", "proposal_id" },
                principalSchema: "personal",
                principalTable: "catalog_proposals",
                principalColumns: new[] { "workspace_id", "id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_line_versions_proposal",
                schema: "personal",
                table: "receipt_line_versions");

            migrationBuilder.DropTable(
                name: "catalog_link_events",
                schema: "personal");

            migrationBuilder.DropIndex(
                name: "ix_line_versions_proposal",
                schema: "personal",
                table: "receipt_line_versions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_receipt_lifecycle_action",
                schema: "personal",
                table: "receipt_lifecycle_audit");

            migrationBuilder.DropIndex(
                name: "ix_commercial_products_redirect",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.DropCheckConstraint(
                name: "ck_commercial_products_redirect",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.DropColumn(
                name: "proposal_id",
                schema: "personal",
                table: "receipt_line_versions");

            migrationBuilder.DropColumn(
                name: "format_changed_from",
                schema: "personal",
                table: "private_alias_overrides");

            migrationBuilder.DropColumn(
                name: "format_changed_from",
                schema: "catalog",
                table: "global_receipt_aliases");

            migrationBuilder.AddCheckConstraint(
                name: "ck_receipt_lifecycle_action",
                schema: "personal",
                table: "receipt_lifecycle_audit",
                sql: "action IN ('Confirmed', 'Revised', 'Reprocessed', 'DraftCancelled', 'Voided')");

            migrationBuilder.CreateIndex(
                name: "IX_commercial_products_redirect_id",
                schema: "catalog",
                table: "commercial_products",
                column: "redirect_id");
        }
    }
}

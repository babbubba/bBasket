using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T21ReceiptAliases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_commercial_products_normalized_name",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.CreateTable(
                name: "global_receipt_aliases",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    chain_id = table.Column<Guid>(type: "uuid", nullable: false),
                    store_id = table.Column<Guid>(type: "uuid", nullable: true),
                    printed_code = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: true),
                    raw_example = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                    normalized_text = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    normalizer_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    format_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    valid_from = table.Column<DateOnly>(type: "date", nullable: false),
                    valid_to = table.Column<DateOnly>(type: "date", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_global_receipt_aliases", x => x.id);
                    table.CheckConstraint("ck_global_receipt_aliases_code", "printed_code IS NULL OR btrim(printed_code) <> ''");
                    table.CheckConstraint("ck_global_receipt_aliases_status", "status IN ('Proposed', 'Verified', 'Conflicting', 'Rejected', 'Deprecated')");
                    table.CheckConstraint("ck_global_receipt_aliases_text", "btrim(normalized_text) <> ''");
                    table.CheckConstraint("ck_global_receipt_aliases_validity", "valid_to IS NULL OR valid_from < valid_to");
                    table.ForeignKey(
                        name: "FK_global_receipt_aliases_commercial_products_product_id",
                        column: x => x.product_id,
                        principalSchema: "catalog",
                        principalTable: "commercial_products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_global_receipt_aliases_product_formats_product_id_format_id",
                        columns: x => new { x.product_id, x.format_id },
                        principalSchema: "catalog",
                        principalTable: "product_formats",
                        principalColumns: new[] { "product_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_global_receipt_aliases_retail_chains_chain_id",
                        column: x => x.chain_id,
                        principalSchema: "catalog",
                        principalTable: "retail_chains",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_global_receipt_aliases_stores_chain_id_store_id",
                        columns: x => new { x.chain_id, x.store_id },
                        principalSchema: "catalog",
                        principalTable: "stores",
                        principalColumns: new[] { "chain_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "private_alias_overrides",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    chain_id = table.Column<Guid>(type: "uuid", nullable: false),
                    store_id = table.Column<Guid>(type: "uuid", nullable: true),
                    printed_code = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: true),
                    normalized_text = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    normalizer_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: true),
                    format_id = table.Column<Guid>(type: "uuid", nullable: true),
                    proposal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    valid_from = table.Column<DateOnly>(type: "date", nullable: false),
                    valid_to = table.Column<DateOnly>(type: "date", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    retired_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_private_alias_overrides", x => x.id);
                    table.CheckConstraint("ck_private_alias_overrides_status", "status IN ('Active', 'Retired')");
                    table.CheckConstraint("ck_private_alias_overrides_target", "(product_id IS NOT NULL OR proposal_id IS NOT NULL) AND (format_id IS NULL OR product_id IS NOT NULL)");
                    table.CheckConstraint("ck_private_alias_overrides_text", "btrim(normalized_text) <> ''");
                    table.CheckConstraint("ck_private_alias_overrides_validity", "valid_to IS NULL OR valid_from < valid_to");
                    table.ForeignKey(
                        name: "FK_private_alias_overrides_commercial_products_product_id",
                        column: x => x.product_id,
                        principalSchema: "catalog",
                        principalTable: "commercial_products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_private_alias_overrides_product_formats_product_id_format_id",
                        columns: x => new { x.product_id, x.format_id },
                        principalSchema: "catalog",
                        principalTable: "product_formats",
                        principalColumns: new[] { "product_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_private_alias_overrides_retail_chains_chain_id",
                        column: x => x.chain_id,
                        principalSchema: "catalog",
                        principalTable: "retail_chains",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_private_alias_overrides_stores_chain_id_store_id",
                        columns: x => new { x.chain_id, x.store_id },
                        principalSchema: "catalog",
                        principalTable: "stores",
                        principalColumns: new[] { "chain_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_private_alias_overrides_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalSchema: "personal",
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_commercial_products_normalized_name_trgm",
                schema: "catalog",
                table: "commercial_products",
                column: "normalized_name")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "ix_global_receipt_aliases_code",
                schema: "catalog",
                table: "global_receipt_aliases",
                columns: new[] { "chain_id", "printed_code", "valid_from", "valid_to" });

            migrationBuilder.CreateIndex(
                name: "IX_global_receipt_aliases_product_id",
                schema: "catalog",
                table: "global_receipt_aliases",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "IX_global_receipt_aliases_product_id_format_id",
                schema: "catalog",
                table: "global_receipt_aliases",
                columns: new[] { "product_id", "format_id" });

            migrationBuilder.CreateIndex(
                name: "ix_global_receipt_aliases_scope_text",
                schema: "catalog",
                table: "global_receipt_aliases",
                columns: new[] { "chain_id", "store_id", "normalized_text" });

            migrationBuilder.CreateIndex(
                name: "ix_global_receipt_aliases_text_trgm",
                schema: "catalog",
                table: "global_receipt_aliases",
                column: "normalized_text")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_private_alias_overrides_chain_id_store_id",
                schema: "personal",
                table: "private_alias_overrides",
                columns: new[] { "chain_id", "store_id" });

            migrationBuilder.CreateIndex(
                name: "ix_private_alias_overrides_code",
                schema: "personal",
                table: "private_alias_overrides",
                columns: new[] { "workspace_id", "chain_id", "printed_code" });

            migrationBuilder.CreateIndex(
                name: "IX_private_alias_overrides_product_id_format_id",
                schema: "personal",
                table: "private_alias_overrides",
                columns: new[] { "product_id", "format_id" });

            migrationBuilder.CreateIndex(
                name: "ix_private_alias_overrides_scope_text",
                schema: "personal",
                table: "private_alias_overrides",
                columns: new[] { "workspace_id", "chain_id", "store_id", "normalized_text" });

            // Explicit collisions. A Verified alias cannot overlap another Verified alias of the same chain/store/code/text
            // with a different target (product + format); the same target may repeat. One Active private override per
            // workspace/scope/text/validity.
            migrationBuilder.Sql("""
                ALTER TABLE catalog.global_receipt_aliases ADD CONSTRAINT ex_global_receipt_aliases_verified_collision
                    EXCLUDE USING gist (
                        chain_id WITH =,
                        (COALESCE(store_id, '00000000-0000-0000-0000-000000000000'::uuid)) WITH =,
                        (COALESCE(printed_code, '')) WITH =,
                        normalized_text WITH =,
                        daterange(valid_from, valid_to, '[)') WITH &&,
                        ((product_id::text || ':' || COALESCE(format_id::text, ''))) WITH <>
                    ) WHERE (status = 'Verified');
                ALTER TABLE personal.private_alias_overrides ADD CONSTRAINT ex_private_alias_overrides_active_scope
                    EXCLUDE USING gist (
                        workspace_id WITH =,
                        chain_id WITH =,
                        (COALESCE(store_id, '00000000-0000-0000-0000-000000000000'::uuid)) WITH =,
                        (COALESCE(printed_code, '')) WITH =,
                        normalized_text WITH =,
                        daterange(valid_from, valid_to, '[)') WITH &&
                    ) WHERE (status = 'Active');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "global_receipt_aliases",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "private_alias_overrides",
                schema: "personal");

            migrationBuilder.DropIndex(
                name: "ix_commercial_products_normalized_name_trgm",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.CreateIndex(
                name: "IX_commercial_products_normalized_name",
                schema: "catalog",
                table: "commercial_products",
                column: "normalized_name");
        }
    }
}

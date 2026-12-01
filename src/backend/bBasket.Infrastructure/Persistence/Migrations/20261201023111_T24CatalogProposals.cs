using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T24CatalogProposals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_processing_jobs_counters",
                schema: "processing",
                table: "jobs");

            migrationBuilder.CreateTable(
                name: "audit_events",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    entity_type = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    correlation_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    delta_json = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audit_events", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "catalog_operations",
                schema: "personal",
                columns: table => new
                {
                    actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    operation = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    payload_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    status_code = table.Column<int>(type: "integer", nullable: false),
                    location = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    result_json = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_catalog_operations", x => new { x.actor_id, x.key_hash });
                    table.ForeignKey(
                        name: "FK_catalog_operations_asp_net_users_actor_id",
                        column: x => x.actor_id,
                        principalSchema: "personal",
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "catalog_proposal_bundles",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    requires_catalog = table.Column<bool>(type: "boolean", nullable: false),
                    requires_alias = table.Column<bool>(type: "boolean", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    submitted_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    catalog_authorization_id = table.Column<Guid>(type: "uuid", nullable: true),
                    catalog_authorization_version = table.Column<long>(type: "bigint", nullable: true),
                    alias_authorization_id = table.Column<Guid>(type: "uuid", nullable: true),
                    alias_authorization_version = table.Column<long>(type: "bigint", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decision_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_catalog_proposal_bundles", x => x.id);
                    table.UniqueConstraint("ak_catalog_proposal_bundle_workspace", x => new { x.workspace_id, x.id });
                    table.CheckConstraint("ck_catalog_proposal_bundles_needs", "requires_catalog OR requires_alias");
                    table.CheckConstraint("ck_catalog_proposal_bundles_status", "status IN ('Draft', 'Submitted', 'Approved', 'Rejected', 'Conflicting', 'Withdrawn')");
                    table.CheckConstraint("ck_catalog_proposal_bundles_version", "version > 0");
                    table.ForeignKey(
                        name: "FK_catalog_proposal_bundles_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalSchema: "personal",
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_catalog_proposal_bundles_creator",
                        columns: x => new { x.workspace_id, x.created_by_user_id },
                        principalSchema: "personal",
                        principalTable: "workspace_accesses",
                        principalColumns: new[] { "workspace_id", "user_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "record_meta",
                schema: "catalog",
                columns: table => new
                {
                    entity_type = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    origin = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_record_meta", x => new { x.entity_type, x.entity_id });
                    table.CheckConstraint("ck_record_meta_origin", "origin IN ('Curator', 'Contribution')");
                    table.CheckConstraint("ck_record_meta_type", "entity_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias')");
                    table.CheckConstraint("ck_record_meta_version", "version > 0");
                });

            migrationBuilder.CreateTable(
                name: "review_items",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    entity_type = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    resolution = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_review_items", x => x.id);
                    table.CheckConstraint("ck_review_items_status", "status IN ('Open', 'Resolved')");
                    table.CheckConstraint("ck_review_items_type", "entity_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias')");
                });

            migrationBuilder.CreateTable(
                name: "catalog_proposals",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bundle_id = table.Column<Guid>(type: "uuid", nullable: false),
                    local_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    target_type = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    payload_json = table.Column<string>(type: "jsonb", nullable: false),
                    fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    depends_on = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    target_canonical_id = table.Column<Guid>(type: "uuid", nullable: true),
                    expected_global_version = table.Column<long>(type: "bigint", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    approved_canonical_id = table.Column<Guid>(type: "uuid", nullable: true),
                    approved_canonical_version = table.Column<long>(type: "bigint", nullable: true),
                    approved_as_reuse = table.Column<bool>(type: "boolean", nullable: false),
                    evidence_kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    evidence_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_catalog_proposals", x => x.id);
                    table.UniqueConstraint("ak_catalog_proposal_workspace", x => new { x.workspace_id, x.id });
                    table.CheckConstraint("ck_catalog_proposals_evidence", "(evidence_kind IS NULL) = (evidence_id IS NULL)");
                    table.CheckConstraint("ck_catalog_proposals_expected", "expected_global_version IS NULL OR (target_canonical_id IS NOT NULL AND expected_global_version > 0)");
                    table.CheckConstraint("ck_catalog_proposals_key", "btrim(local_key) <> ''");
                    table.CheckConstraint("ck_catalog_proposals_status", "status IN ('Draft', 'Submitted', 'Approved', 'Rejected', 'Conflicting', 'Withdrawn')");
                    table.CheckConstraint("ck_catalog_proposals_type", "target_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias')");
                    table.ForeignKey(
                        name: "fk_catalog_proposals_bundle",
                        columns: x => new { x.workspace_id, x.bundle_id },
                        principalSchema: "personal",
                        principalTable: "catalog_proposal_bundles",
                        principalColumns: new[] { "workspace_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "catalog_contribution_sources",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    proposal_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bundle_id = table.Column<Guid>(type: "uuid", nullable: false),
                    canonical_type = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    canonical_id = table.Column<Guid>(type: "uuid", nullable: false),
                    canonical_version = table.Column<long>(type: "bigint", nullable: false),
                    required_authorization_type = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false, computedColumnSql: "CASE canonical_type WHEN 'GlobalReceiptAlias' THEN 'Alias' ELSE 'Catalog' END::varchar(24)", stored: true),
                    authorization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    authorization_version = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    is_reuse = table.Column<bool>(type: "boolean", nullable: false),
                    evidence_kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    evidence_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_catalog_contribution_sources", x => x.id);
                    table.CheckConstraint("ck_catalog_sources_evidence", "(evidence_kind IS NULL) = (evidence_id IS NULL)");
                    table.CheckConstraint("ck_catalog_sources_status", "status IN ('Active', 'Revoked')");
                    table.CheckConstraint("ck_catalog_sources_type", "canonical_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias')");
                    table.CheckConstraint("ck_catalog_sources_version", "canonical_version > 0 AND authorization_version > 0");
                    table.ForeignKey(
                        name: "fk_catalog_sources_authorization",
                        columns: x => new { x.workspace_id, x.required_authorization_type, x.authorization_id },
                        principalSchema: "personal",
                        principalTable: "contribution_authorizations",
                        principalColumns: new[] { "workspace_id", "type", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_catalog_sources_proposal",
                        columns: x => new { x.workspace_id, x.proposal_id },
                        principalSchema: "personal",
                        principalTable: "catalog_proposals",
                        principalColumns: new[] { "workspace_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_private_alias_overrides_workspace_id_proposal_id",
                schema: "personal",
                table: "private_alias_overrides",
                columns: new[] { "workspace_id", "proposal_id" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_processing_jobs_counters",
                schema: "processing",
                table: "jobs",
                sql: "attempt BETWEEN 1 AND 3 AND draft_version > 0 AND dispatch_generation > 0 AND execution_generation >= 0 AND calls_used BETWEEN 0 AND call_budget AND call_budget BETWEEN 1 AND 64");

            migrationBuilder.CreateIndex(
                name: "ix_audit_events_entity",
                schema: "catalog",
                table: "audit_events",
                columns: new[] { "entity_type", "entity_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "IX_catalog_contribution_sources_workspace_id_required_authoriz~",
                schema: "personal",
                table: "catalog_contribution_sources",
                columns: new[] { "workspace_id", "required_authorization_type", "authorization_id" });

            migrationBuilder.CreateIndex(
                name: "ix_catalog_sources_canonical",
                schema: "personal",
                table: "catalog_contribution_sources",
                columns: new[] { "canonical_type", "canonical_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_catalog_sources_workspace_status",
                schema: "personal",
                table: "catalog_contribution_sources",
                columns: new[] { "workspace_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ux_catalog_sources_proposal",
                schema: "personal",
                table: "catalog_contribution_sources",
                columns: new[] { "workspace_id", "proposal_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_catalog_proposal_bundles_queue",
                schema: "personal",
                table: "catalog_proposal_bundles",
                columns: new[] { "status", "submitted_at" });

            migrationBuilder.CreateIndex(
                name: "IX_catalog_proposal_bundles_workspace_id_created_by_user_id",
                schema: "personal",
                table: "catalog_proposal_bundles",
                columns: new[] { "workspace_id", "created_by_user_id" });

            migrationBuilder.CreateIndex(
                name: "ux_catalog_proposal_bundles_open_fingerprint",
                schema: "personal",
                table: "catalog_proposal_bundles",
                columns: new[] { "workspace_id", "fingerprint" },
                unique: true,
                filter: "status IN ('Draft', 'Submitted')");

            migrationBuilder.CreateIndex(
                name: "IX_catalog_proposals_workspace_id_bundle_id",
                schema: "personal",
                table: "catalog_proposals",
                columns: new[] { "workspace_id", "bundle_id" });

            migrationBuilder.CreateIndex(
                name: "ux_catalog_proposals_fingerprint",
                schema: "personal",
                table: "catalog_proposals",
                columns: new[] { "bundle_id", "fingerprint" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_catalog_proposals_key",
                schema: "personal",
                table: "catalog_proposals",
                columns: new[] { "bundle_id", "local_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_review_items_open_entity",
                schema: "catalog",
                table: "review_items",
                columns: new[] { "entity_type", "entity_id" },
                unique: true,
                filter: "status = 'Open'");

            // No proposal existed before this migration, so a pointer can only be stale; an override that stood for a
            // proposal only (no product) cannot have been created through the API and is dropped.
            migrationBuilder.Sql("UPDATE personal.private_alias_overrides SET proposal_id = NULL WHERE proposal_id IS NOT NULL AND product_id IS NOT NULL;");
            migrationBuilder.Sql("DELETE FROM personal.private_alias_overrides WHERE proposal_id IS NOT NULL;");

            migrationBuilder.AddForeignKey(
                name: "fk_private_alias_overrides_proposal",
                schema: "personal",
                table: "private_alias_overrides",
                columns: new[] { "workspace_id", "proposal_id" },
                principalSchema: "personal",
                principalTable: "catalog_proposals",
                principalColumns: new[] { "workspace_id", "id" },
                onDelete: ReferentialAction.Restrict);

            // Unique normalized identity of Verified records (the T20 gap): brands per country, products per
            // brand + name + variant. Pre-existing duplicates keep the lowest id Verified and are parked as Conflicting.
            migrationBuilder.Sql("""
                UPDATE catalog.brands b SET status = 'Conflicting' WHERE status = 'Verified' AND EXISTS (
                    SELECT 1 FROM catalog.brands o WHERE o.status = 'Verified' AND o.id < b.id
                    AND COALESCE(o.country, '') = COALESCE(b.country, '') AND o.normalized_name = b.normalized_name);
                UPDATE catalog.commercial_products p SET status = 'Conflicting' WHERE status = 'Verified' AND normalized_name <> '' AND EXISTS (
                    SELECT 1 FROM catalog.commercial_products o WHERE o.status = 'Verified' AND o.id < p.id
                    AND COALESCE(o.brand_id, '00000000-0000-0000-0000-000000000000'::uuid) = COALESCE(p.brand_id, '00000000-0000-0000-0000-000000000000'::uuid)
                    AND o.normalized_name = p.normalized_name AND lower(btrim(COALESCE(o.variant, ''))) = lower(btrim(COALESCE(p.variant, ''))));
                CREATE UNIQUE INDEX ux_brands_verified_identity ON catalog.brands (COALESCE(country, ''), normalized_name)
                    WHERE status = 'Verified';
                CREATE UNIQUE INDEX ux_commercial_products_verified_identity ON catalog.commercial_products (
                    COALESCE(brand_id, '00000000-0000-0000-0000-000000000000'::uuid), normalized_name, lower(btrim(COALESCE(variant, ''))))
                    WHERE status = 'Verified' AND normalized_name <> '';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS catalog.ux_commercial_products_verified_identity; DROP INDEX IF EXISTS catalog.ux_brands_verified_identity;");

            migrationBuilder.DropForeignKey(
                name: "fk_private_alias_overrides_proposal",
                schema: "personal",
                table: "private_alias_overrides");

            migrationBuilder.DropTable(
                name: "audit_events",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "catalog_contribution_sources",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "catalog_operations",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "record_meta",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "review_items",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "catalog_proposals",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "catalog_proposal_bundles",
                schema: "personal");

            migrationBuilder.DropIndex(
                name: "IX_private_alias_overrides_workspace_id_proposal_id",
                schema: "personal",
                table: "private_alias_overrides");

            migrationBuilder.DropCheckConstraint(
                name: "ck_processing_jobs_counters",
                schema: "processing",
                table: "jobs");

            migrationBuilder.AddCheckConstraint(
                name: "ck_processing_jobs_counters",
                schema: "processing",
                table: "jobs",
                sql: "attempt BETWEEN 1 AND 3 AND draft_version > 0 AND dispatch_generation > 0 AND execution_generation >= 0 AND calls_used BETWEEN 0 AND call_budget AND call_budget BETWEEN 1 AND 8");
        }
    }
}

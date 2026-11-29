using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "personal");

            migrationBuilder.EnsureSchema(
                name: "catalog");

            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:btree_gist", ",,")
                .Annotation("Npgsql:PostgresExtension:pg_trgm", ",,");

            migrationBuilder.CreateTable(
                name: "asp_net_roles",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    normalized_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    concurrency_stamp = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_asp_net_roles", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "asp_net_users",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    user_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    normalized_user_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    normalized_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    email_confirmed = table.Column<bool>(type: "boolean", nullable: false),
                    password_hash = table.Column<string>(type: "text", nullable: true),
                    security_stamp = table.Column<string>(type: "text", nullable: true),
                    concurrency_stamp = table.Column<string>(type: "text", nullable: true),
                    phone_number = table.Column<string>(type: "text", nullable: true),
                    phone_number_confirmed = table.Column<bool>(type: "boolean", nullable: false),
                    two_factor_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    lockout_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    lockout_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    access_failed_count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_asp_net_users", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "commercial_products",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    canonical_name = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: false),
                    is_verified = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_commercial_products", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "retail_chains",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    canonical_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    country = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_retail_chains", x => x.id);
                    table.CheckConstraint("ck_retail_chains_country", "country ~ '^[A-Z]{2}$'");
                });

            migrationBuilder.CreateTable(
                name: "workspaces",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_workspaces", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "asp_net_role_claims",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    role_id = table.Column<Guid>(type: "uuid", nullable: false),
                    claim_type = table.Column<string>(type: "text", nullable: true),
                    claim_value = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_asp_net_role_claims", x => x.id);
                    table.ForeignKey(
                        name: "FK_asp_net_role_claims_asp_net_roles_role_id",
                        column: x => x.role_id,
                        principalSchema: "personal",
                        principalTable: "asp_net_roles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "account_grants",
                schema: "personal",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    capability = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_account_grants", x => new { x.user_id, x.capability });
                    table.CheckConstraint("ck_account_grants_capability", "capability IN ('CatalogCurator', 'AiConfigurationAdmin', 'ConfirmReceiptDiscrepancy')");
                    table.ForeignKey(
                        name: "FK_account_grants_asp_net_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "personal",
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "asp_net_user_claims",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    claim_type = table.Column<string>(type: "text", nullable: true),
                    claim_value = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_asp_net_user_claims", x => x.id);
                    table.ForeignKey(
                        name: "FK_asp_net_user_claims_asp_net_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "personal",
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "asp_net_user_logins",
                schema: "personal",
                columns: table => new
                {
                    login_provider = table.Column<string>(type: "text", nullable: false),
                    provider_key = table.Column<string>(type: "text", nullable: false),
                    provider_display_name = table.Column<string>(type: "text", nullable: true),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_asp_net_user_logins", x => new { x.login_provider, x.provider_key });
                    table.ForeignKey(
                        name: "FK_asp_net_user_logins_asp_net_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "personal",
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "asp_net_user_roles",
                schema: "personal",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_asp_net_user_roles", x => new { x.user_id, x.role_id });
                    table.ForeignKey(
                        name: "FK_asp_net_user_roles_asp_net_roles_role_id",
                        column: x => x.role_id,
                        principalSchema: "personal",
                        principalTable: "asp_net_roles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_asp_net_user_roles_asp_net_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "personal",
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "asp_net_user_tokens",
                schema: "personal",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    login_provider = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    value = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_asp_net_user_tokens", x => new { x.user_id, x.login_provider, x.name });
                    table.ForeignKey(
                        name: "FK_asp_net_user_tokens_asp_net_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "personal",
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "product_formats",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    net_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    net_unit = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    sale_unit = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    valid_from = table.Column<DateOnly>(type: "date", nullable: false),
                    valid_to = table.Column<DateOnly>(type: "date", nullable: true),
                    is_verified = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_product_formats", x => x.id);
                    table.UniqueConstraint("AK_product_formats_product_id_id", x => new { x.product_id, x.id });
                    table.CheckConstraint("ck_product_formats_net", "(net_quantity IS NULL AND net_unit IS NULL) OR (net_quantity IS NOT NULL AND net_quantity > 0 AND net_unit IS NOT NULL)");
                    table.CheckConstraint("ck_product_formats_validity", "valid_to IS NULL OR valid_from < valid_to");
                    table.CheckConstraint("ck_product_formats_version", "version > 0");
                    table.ForeignKey(
                        name: "FK_product_formats_commercial_products_product_id",
                        column: x => x.product_id,
                        principalSchema: "catalog",
                        principalTable: "commercial_products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "stores",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    chain_id = table.Column<Guid>(type: "uuid", nullable: false),
                    verified_store_code = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: true),
                    address = table.Column<string>(type: "text", nullable: true),
                    city = table.Column<string>(type: "text", nullable: true),
                    postal_code = table.Column<string>(type: "text", nullable: true),
                    time_zone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    is_verified = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stores", x => x.id);
                    table.UniqueConstraint("AK_stores_chain_id_id", x => new { x.chain_id, x.id });
                    table.CheckConstraint("ck_stores_verified_code", "verified_store_code IS NULL OR (is_verified AND btrim(verified_store_code) <> '')");
                    table.ForeignKey(
                        name: "FK_stores_retail_chains_chain_id",
                        column: x => x.chain_id,
                        principalSchema: "catalog",
                        principalTable: "retail_chains",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "workspace_accesses",
                schema: "personal",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_workspace_accesses", x => new { x.workspace_id, x.user_id });
                    table.ForeignKey(
                        name: "FK_workspace_accesses_asp_net_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "personal",
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_workspace_accesses_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalSchema: "personal",
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "contribution_authorizations",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    scope_id = table.Column<Guid>(type: "uuid", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    is_current = table.Column<bool>(type: "boolean", nullable: false),
                    is_authorized = table.Column<bool>(type: "boolean", nullable: false),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_contribution_authorizations", x => x.id);
                    table.UniqueConstraint("ak_contribution_authorization_workspace", x => new { x.workspace_id, x.type, x.id });
                    table.CheckConstraint("ck_contribution_authorizations_type", "type IN ('Price', 'Catalog', 'Alias', 'Nutrition') AND (type <> 'Price' OR scope_id IS NULL)");
                    table.CheckConstraint("ck_contribution_authorizations_version", "version > 0");
                    table.ForeignKey(
                        name: "fk_contribution_authorization_actor",
                        columns: x => new { x.workspace_id, x.decided_by_user_id },
                        principalSchema: "personal",
                        principalTable: "workspace_accesses",
                        principalColumns: new[] { "workspace_id", "user_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "economic_components",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    snapshot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_published = table.Column<bool>(type: "boolean", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: true, computedColumnSql: "CASE WHEN NOT is_published THEN snapshot_id END", stored: true),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: true, computedColumnSql: "CASE WHEN is_published THEN snapshot_id END", stored: true),
                    primary_source_fragment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_allocation = table.Column<int>(type: "integer", nullable: true),
                    line_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    event_key = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    signed_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    inclusion = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    parent_component_id = table.Column<Guid>(type: "uuid", nullable: true),
                    required_parent_inclusion = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false, computedColumnSql: "'Counted'::varchar(24)", stored: true),
                    attribution = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    reason = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_economic_components", x => x.id);
                    table.UniqueConstraint("ak_economic_components_snapshot", x => new { x.workspace_id, x.receipt_id, x.snapshot_id, x.is_published, x.id });
                    table.CheckConstraint("ck_economic_components_allocation", "source_allocation IS NULL OR (inclusion = 'Counted' AND source_allocation >= 0)");
                    table.CheckConstraint("ck_economic_components_event", "btrim(event_key) <> ''");
                    table.CheckConstraint("ck_economic_components_inclusion", "(inclusion = 'Counted' AND signed_amount IS NOT NULL AND kind <> 'Unknown' AND parent_component_id IS NULL)\nOR (inclusion = 'IncludedInOther' AND parent_component_id IS NOT NULL AND parent_component_id <> id\n    AND reason IS NOT NULL AND btrim(reason) <> '')\nOR (inclusion = 'Unknown' AND parent_component_id IS NULL)");
                    table.CheckConstraint("ck_economic_components_parent", "(draft_id IS NULL) <> (revision_id IS NULL)");
                    table.CheckConstraint("ck_economic_components_sign", "kind NOT IN ('Discount', 'Return') OR signed_amount <= 0");
                    table.ForeignKey(
                        name: "fk_economic_components_parent",
                        columns: x => new { x.workspace_id, x.receipt_id, x.snapshot_id, x.is_published, x.parent_component_id },
                        principalSchema: "personal",
                        principalTable: "economic_components",
                        principalColumns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "economic_evidence",
                schema: "personal",
                columns: table => new
                {
                    component_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    snapshot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_published = table.Column<bool>(type: "boolean", nullable: false),
                    fragment_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_economic_evidence", x => new { x.component_id, x.sequence });
                    table.CheckConstraint("ck_economic_evidence_sequence", "sequence >= 0");
                    table.ForeignKey(
                        name: "fk_economic_evidence_component",
                        columns: x => new { x.workspace_id, x.receipt_id, x.snapshot_id, x.is_published, x.component_id },
                        principalSchema: "personal",
                        principalTable: "economic_components",
                        principalColumns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "price_observation_sources",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_identity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_published_revision = table.Column<bool>(type: "boolean", nullable: false, computedColumnSql: "true", stored: true),
                    authorization_id = table.Column<Guid>(type: "uuid", nullable: true),
                    required_authorization_type = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false, computedColumnSql: "'Price'::varchar(24)", stored: true),
                    rule_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    reason = table.Column<string>(type: "text", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_price_observation_sources", x => x.id);
                    table.CheckConstraint("ck_price_sources_pending", "status IN ('PendingIdentity', 'PendingAuthorization', 'PendingReview', 'Ineligible', 'Withdrawn')");
                    table.CheckConstraint("ck_price_sources_rule", "btrim(rule_version) <> ''");
                    table.ForeignKey(
                        name: "fk_price_sources_authorization",
                        columns: x => new { x.workspace_id, x.required_authorization_type, x.authorization_id },
                        principalSchema: "personal",
                        principalTable: "contribution_authorizations",
                        principalColumns: new[] { "workspace_id", "type", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "raw_printed_fragments",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    snapshot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_published = table.Column<bool>(type: "boolean", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: true, computedColumnSql: "CASE WHEN NOT is_published THEN snapshot_id END", stored: true),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: true, computedColumnSql: "CASE WHEN is_published THEN snapshot_id END", stored: true),
                    origin = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    page_index = table.Column<int>(type: "integer", nullable: true),
                    segment_index = table.Column<int>(type: "integer", nullable: true),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    raw_text = table.Column<string>(type: "text", nullable: true),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_raw_printed_fragments", x => x.id);
                    table.UniqueConstraint("ak_fragments_snapshot", x => new { x.workspace_id, x.receipt_id, x.snapshot_id, x.is_published, x.id });
                    table.CheckConstraint("ck_fragments_origin", "origin = 'Manual' OR (origin = 'Printed' AND page_index IS NOT NULL)");
                    table.CheckConstraint("ck_fragments_position", "sequence >= 0 AND (page_index IS NULL OR page_index >= 0) AND (segment_index IS NULL OR segment_index >= 0)");
                    table.CheckConstraint("ck_raw_printed_fragments_parent", "(draft_id IS NULL) <> (revision_id IS NULL)");
                });

            migrationBuilder.CreateTable(
                name: "receipt_drafts",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    base_published_revision_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    store_id = table.Column<Guid>(type: "uuid", nullable: true),
                    merchant_name = table.Column<string>(type: "text", nullable: true),
                    merchant_address = table.Column<string>(type: "text", nullable: true),
                    merchant_vat_number = table.Column<string>(type: "text", nullable: true),
                    receipt_number = table.Column<string>(type: "text", nullable: true),
                    purchase_date = table.Column<DateOnly>(type: "date", nullable: true),
                    purchase_time = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    time_zone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    declared_total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_drafts", x => x.id);
                    table.UniqueConstraint("AK_receipt_drafts_workspace_id_receipt_id_id", x => new { x.workspace_id, x.receipt_id, x.id });
                    table.CheckConstraint("ck_receipt_drafts_currency", "currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_receipt_drafts_status", "status IN ('Draft', 'Processing', 'NeedsReview', 'Failed', 'Cancelled', 'Published', 'Superseded')");
                    table.CheckConstraint("ck_receipt_drafts_version", "version > 0");
                    table.ForeignKey(
                        name: "FK_receipt_drafts_stores_store_id",
                        column: x => x.store_id,
                        principalSchema: "catalog",
                        principalTable: "stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "receipt_line_identities",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_line_identities", x => x.id);
                    table.UniqueConstraint("ak_line_identities_receipt", x => new { x.workspace_id, x.receipt_id, x.id });
                });

            migrationBuilder.CreateTable(
                name: "receipt_line_lineage",
                schema: "personal",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    old_line_identity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    new_line_identity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    relation = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    reason = table.Column<string>(type: "text", nullable: false),
                    is_published = table.Column<bool>(type: "boolean", nullable: false, computedColumnSql: "true", stored: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_line_lineage", x => new { x.workspace_id, x.receipt_id, x.revision_id, x.old_line_identity_id, x.new_line_identity_id });
                    table.CheckConstraint("ck_line_lineage_distinct", "old_line_identity_id <> new_line_identity_id AND btrim(reason) <> ''");
                    table.ForeignKey(
                        name: "fk_line_lineage_origin",
                        columns: x => new { x.workspace_id, x.receipt_id, x.old_line_identity_id },
                        principalSchema: "personal",
                        principalTable: "receipt_line_identities",
                        principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "receipt_line_versions",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    snapshot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_published = table.Column<bool>(type: "boolean", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: true, computedColumnSql: "CASE WHEN NOT is_published THEN snapshot_id END", stored: true),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: true, computedColumnSql: "CASE WHEN is_published THEN snapshot_id END", stored: true),
                    line_identity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    raw_text = table.Column<string>(type: "text", nullable: true),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    printed_code = table.Column<string>(type: "text", nullable: true),
                    product_id = table.Column<Guid>(type: "uuid", nullable: true),
                    format_id = table.Column<Guid>(type: "uuid", nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    sale_unit = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    printed_unit_price = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    computed_unit_price = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    printed_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    net_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    vat_rate = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: true),
                    quantity_source = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    unit_price_source = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    format_net_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    format_net_unit = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    resolution_source = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_line_versions", x => x.id);
                    table.UniqueConstraint("ak_line_versions_identity", x => new { x.workspace_id, x.receipt_id, x.snapshot_id, x.is_published, x.line_identity_id });
                    table.UniqueConstraint("ak_line_versions_snapshot", x => new { x.workspace_id, x.receipt_id, x.snapshot_id, x.is_published, x.id });
                    table.UniqueConstraint("ak_line_versions_source", x => new { x.workspace_id, x.receipt_id, x.snapshot_id, x.is_published, x.line_identity_id, x.id });
                    table.CheckConstraint("ck_line_versions_format", "format_id IS NULL OR product_id IS NOT NULL");
                    table.CheckConstraint("ck_line_versions_quantity", "quantity >= 0");
                    table.CheckConstraint("ck_line_versions_sequence", "sequence >= 0");
                    table.CheckConstraint("ck_receipt_line_versions_parent", "(draft_id IS NULL) <> (revision_id IS NULL)");
                    table.ForeignKey(
                        name: "FK_receipt_line_versions_commercial_products_product_id",
                        column: x => x.product_id,
                        principalSchema: "catalog",
                        principalTable: "commercial_products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_receipt_line_versions_product_formats_product_id_format_id",
                        columns: x => new { x.product_id, x.format_id },
                        principalSchema: "catalog",
                        principalTable: "product_formats",
                        principalColumns: new[] { "product_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_line_versions_identity",
                        columns: x => new { x.workspace_id, x.receipt_id, x.line_identity_id },
                        principalSchema: "personal",
                        principalTable: "receipt_line_identities",
                        principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_receipt_line_versions_draft",
                        columns: x => new { x.workspace_id, x.receipt_id, x.draft_id },
                        principalSchema: "personal",
                        principalTable: "receipt_drafts",
                        principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "receipt_payments",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    snapshot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_published = table.Column<bool>(type: "boolean", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: true, computedColumnSql: "CASE WHEN NOT is_published THEN snapshot_id END", stored: true),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: true, computedColumnSql: "CASE WHEN is_published THEN snapshot_id END", stored: true),
                    kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    applied_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    tendered = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    change = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_payments", x => x.id);
                    table.CheckConstraint("ck_receipt_payments_cash", "tendered >= 0 AND change >= 0");
                    table.CheckConstraint("ck_receipt_payments_parent", "(draft_id IS NULL) <> (revision_id IS NULL)");
                    table.ForeignKey(
                        name: "fk_receipt_payments_draft",
                        columns: x => new { x.workspace_id, x.receipt_id, x.draft_id },
                        principalSchema: "personal",
                        principalTable: "receipt_drafts",
                        principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "receipt_revisions",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_revision_id = table.Column<Guid>(type: "uuid", nullable: true),
                    revision_number = table.Column<int>(type: "integer", nullable: false),
                    published_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: true),
                    reconciliation_status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    store_id = table.Column<Guid>(type: "uuid", nullable: true),
                    merchant_name = table.Column<string>(type: "text", nullable: true),
                    merchant_address = table.Column<string>(type: "text", nullable: true),
                    merchant_vat_number = table.Column<string>(type: "text", nullable: true),
                    receipt_number = table.Column<string>(type: "text", nullable: true),
                    purchase_date = table.Column<DateOnly>(type: "date", nullable: false),
                    purchase_time = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    time_zone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    declared_total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    computed_due = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_revisions", x => x.id);
                    table.UniqueConstraint("AK_receipt_revisions_workspace_id_receipt_id_id", x => new { x.workspace_id, x.receipt_id, x.id });
                    table.CheckConstraint("ck_receipt_revisions_currency", "currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_receipt_revisions_number", "revision_number > 0");
                    table.CheckConstraint("ck_receipt_revisions_previous", "(previous_revision_id IS NOT NULL AND previous_revision_id <> id AND revision_number > 1)\nOR (previous_revision_id IS NULL AND revision_number = 1)");
                    table.CheckConstraint("ck_receipt_revisions_reconciliation", "(reconciliation_status = 'Reconciled' AND computed_due = declared_total)\nOR (reconciliation_status = 'Discrepancy' AND reason IS NOT NULL AND btrim(reason) <> '')");
                    table.ForeignKey(
                        name: "FK_receipt_revisions_stores_store_id",
                        column: x => x.store_id,
                        principalSchema: "catalog",
                        principalTable: "stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_receipt_revisions_actor",
                        columns: x => new { x.workspace_id, x.published_by_user_id },
                        principalSchema: "personal",
                        principalTable: "workspace_accesses",
                        principalColumns: new[] { "workspace_id", "user_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_receipt_revisions_previous",
                        columns: x => new { x.workspace_id, x.receipt_id, x.previous_revision_id },
                        principalSchema: "personal",
                        principalTable: "receipt_revisions",
                        principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "receipts",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    published_revision_id = table.Column<Guid>(type: "uuid", nullable: true),
                    working_draft_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipts", x => x.id);
                    table.UniqueConstraint("AK_receipts_workspace_id_id", x => new { x.workspace_id, x.id });
                    table.CheckConstraint("ck_receipts_status", "(status = 'Unpublished' AND published_revision_id IS NULL)\nOR (status = 'Active' AND published_revision_id IS NOT NULL)\nOR (status = 'Voided' AND working_draft_id IS NULL)");
                    table.CheckConstraint("ck_receipts_version", "version > 0");
                    table.ForeignKey(
                        name: "FK_receipts_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalSchema: "personal",
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_receipts_published_revision",
                        columns: x => new { x.workspace_id, x.id, x.published_revision_id },
                        principalSchema: "personal",
                        principalTable: "receipt_revisions",
                        principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_receipts_working_draft",
                        columns: x => new { x.workspace_id, x.id, x.working_draft_id },
                        principalSchema: "personal",
                        principalTable: "receipt_drafts",
                        principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_asp_net_role_claims_role_id",
                schema: "personal",
                table: "asp_net_role_claims",
                column: "role_id");

            migrationBuilder.CreateIndex(
                name: "RoleNameIndex",
                schema: "personal",
                table: "asp_net_roles",
                column: "normalized_name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_asp_net_user_claims_user_id",
                schema: "personal",
                table: "asp_net_user_claims",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "IX_asp_net_user_logins_user_id",
                schema: "personal",
                table: "asp_net_user_logins",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "IX_asp_net_user_roles_role_id",
                schema: "personal",
                table: "asp_net_user_roles",
                column: "role_id");

            migrationBuilder.CreateIndex(
                name: "EmailIndex",
                schema: "personal",
                table: "asp_net_users",
                column: "normalized_email");

            migrationBuilder.CreateIndex(
                name: "UserNameIndex",
                schema: "personal",
                table: "asp_net_users",
                column: "normalized_user_name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_contribution_authorizations_workspace_id_decided_by_user_id",
                schema: "personal",
                table: "contribution_authorizations",
                columns: new[] { "workspace_id", "decided_by_user_id" });

            migrationBuilder.CreateIndex(
                name: "ux_contribution_authorization_current",
                schema: "personal",
                table: "contribution_authorizations",
                columns: new[] { "workspace_id", "type", "scope_id" },
                unique: true,
                filter: "is_current")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ux_contribution_authorization_version",
                schema: "personal",
                table: "contribution_authorizations",
                columns: new[] { "workspace_id", "type", "scope_id", "version" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_economic_components_workspace_id_receipt_id_draft_id",
                schema: "personal",
                table: "economic_components",
                columns: new[] { "workspace_id", "receipt_id", "draft_id" });

            migrationBuilder.CreateIndex(
                name: "IX_economic_components_workspace_id_receipt_id_revision_id",
                schema: "personal",
                table: "economic_components",
                columns: new[] { "workspace_id", "receipt_id", "revision_id" });

            migrationBuilder.CreateIndex(
                name: "IX_economic_components_workspace_id_receipt_id_snapshot_id_is_~",
                schema: "personal",
                table: "economic_components",
                columns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "line_version_id" });

            migrationBuilder.CreateIndex(
                name: "IX_economic_components_workspace_id_receipt_id_snapshot_id_is~1",
                schema: "personal",
                table: "economic_components",
                columns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "parent_component_id" });

            migrationBuilder.CreateIndex(
                name: "IX_economic_components_workspace_id_receipt_id_snapshot_id_is~2",
                schema: "personal",
                table: "economic_components",
                columns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "primary_source_fragment_id" });

            migrationBuilder.CreateIndex(
                name: "ux_economic_components_event",
                schema: "personal",
                table: "economic_components",
                columns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "event_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_economic_components_parent_kind",
                schema: "personal",
                table: "economic_components",
                columns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "id", "inclusion" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_economic_evidence_component_id_fragment_id",
                schema: "personal",
                table: "economic_evidence",
                columns: new[] { "component_id", "fragment_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_economic_evidence_workspace_id_receipt_id_snapshot_id_is_p~1",
                schema: "personal",
                table: "economic_evidence",
                columns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "fragment_id" });

            migrationBuilder.CreateIndex(
                name: "IX_economic_evidence_workspace_id_receipt_id_snapshot_id_is_pu~",
                schema: "personal",
                table: "economic_evidence",
                columns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "component_id" });

            migrationBuilder.CreateIndex(
                name: "IX_price_observation_sources_workspace_id_receipt_id_revision_~",
                schema: "personal",
                table: "price_observation_sources",
                columns: new[] { "workspace_id", "receipt_id", "revision_id", "is_published_revision", "line_identity_id", "line_version_id" });

            migrationBuilder.CreateIndex(
                name: "IX_price_observation_sources_workspace_id_required_authorizati~",
                schema: "personal",
                table: "price_observation_sources",
                columns: new[] { "workspace_id", "required_authorization_type", "authorization_id" });

            migrationBuilder.CreateIndex(
                name: "ux_price_sources_snapshot_rule",
                schema: "personal",
                table: "price_observation_sources",
                columns: new[] { "workspace_id", "revision_id", "line_identity_id", "rule_version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_product_formats_product_id_version",
                schema: "catalog",
                table: "product_formats",
                columns: new[] { "product_id", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_raw_printed_fragments_workspace_id_receipt_id_draft_id",
                schema: "personal",
                table: "raw_printed_fragments",
                columns: new[] { "workspace_id", "receipt_id", "draft_id" });

            migrationBuilder.CreateIndex(
                name: "IX_raw_printed_fragments_workspace_id_receipt_id_revision_id",
                schema: "personal",
                table: "raw_printed_fragments",
                columns: new[] { "workspace_id", "receipt_id", "revision_id" });

            migrationBuilder.CreateIndex(
                name: "ux_fragments_sequence",
                schema: "personal",
                table: "raw_printed_fragments",
                columns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_receipt_drafts_store_id",
                schema: "personal",
                table: "receipt_drafts",
                column: "store_id");

            migrationBuilder.CreateIndex(
                name: "IX_receipt_drafts_workspace_id_receipt_id_base_published_revis~",
                schema: "personal",
                table: "receipt_drafts",
                columns: new[] { "workspace_id", "receipt_id", "base_published_revision_id" });

            migrationBuilder.CreateIndex(
                name: "ux_receipt_drafts_one_working",
                schema: "personal",
                table: "receipt_drafts",
                columns: new[] { "workspace_id", "receipt_id" },
                unique: true,
                filter: "status IN ('Draft', 'Processing', 'NeedsReview', 'Failed')");

            migrationBuilder.CreateIndex(
                name: "IX_receipt_line_lineage_workspace_id_receipt_id_old_line_ident~",
                schema: "personal",
                table: "receipt_line_lineage",
                columns: new[] { "workspace_id", "receipt_id", "old_line_identity_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_line_lineage_workspace_id_receipt_id_revision_id_is~",
                schema: "personal",
                table: "receipt_line_lineage",
                columns: new[] { "workspace_id", "receipt_id", "revision_id", "is_published", "new_line_identity_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_line_versions_product_id_format_id",
                schema: "personal",
                table: "receipt_line_versions",
                columns: new[] { "product_id", "format_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_line_versions_workspace_id_receipt_id_draft_id",
                schema: "personal",
                table: "receipt_line_versions",
                columns: new[] { "workspace_id", "receipt_id", "draft_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_line_versions_workspace_id_receipt_id_line_identity~",
                schema: "personal",
                table: "receipt_line_versions",
                columns: new[] { "workspace_id", "receipt_id", "line_identity_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_line_versions_workspace_id_receipt_id_revision_id",
                schema: "personal",
                table: "receipt_line_versions",
                columns: new[] { "workspace_id", "receipt_id", "revision_id" });

            migrationBuilder.CreateIndex(
                name: "ux_line_versions_sequence",
                schema: "personal",
                table: "receipt_line_versions",
                columns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_receipt_payments_workspace_id_receipt_id_draft_id",
                schema: "personal",
                table: "receipt_payments",
                columns: new[] { "workspace_id", "receipt_id", "draft_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_payments_workspace_id_receipt_id_revision_id",
                schema: "personal",
                table: "receipt_payments",
                columns: new[] { "workspace_id", "receipt_id", "revision_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_revisions_store_id",
                schema: "personal",
                table: "receipt_revisions",
                column: "store_id");

            migrationBuilder.CreateIndex(
                name: "IX_receipt_revisions_workspace_id_published_by_user_id",
                schema: "personal",
                table: "receipt_revisions",
                columns: new[] { "workspace_id", "published_by_user_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_revisions_workspace_id_receipt_id_previous_revision~",
                schema: "personal",
                table: "receipt_revisions",
                columns: new[] { "workspace_id", "receipt_id", "previous_revision_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_revisions_workspace_id_receipt_id_revision_number",
                schema: "personal",
                table: "receipt_revisions",
                columns: new[] { "workspace_id", "receipt_id", "revision_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_receipts_workspace_id_id_published_revision_id",
                schema: "personal",
                table: "receipts",
                columns: new[] { "workspace_id", "id", "published_revision_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipts_workspace_id_id_working_draft_id",
                schema: "personal",
                table: "receipts",
                columns: new[] { "workspace_id", "id", "working_draft_id" });

            migrationBuilder.CreateIndex(
                name: "IX_retail_chains_country_canonical_name",
                schema: "catalog",
                table: "retail_chains",
                columns: new[] { "country", "canonical_name" });

            migrationBuilder.CreateIndex(
                name: "IX_stores_chain_id_verified_store_code",
                schema: "catalog",
                table: "stores",
                columns: new[] { "chain_id", "verified_store_code" },
                unique: true,
                filter: "verified_store_code IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_workspace_accesses_user_id",
                schema: "personal",
                table: "workspace_accesses",
                column: "user_id");

            migrationBuilder.AddForeignKey(
                name: "fk_economic_components_draft",
                schema: "personal",
                table: "economic_components",
                columns: new[] { "workspace_id", "receipt_id", "draft_id" },
                principalSchema: "personal",
                principalTable: "receipt_drafts",
                principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_economic_components_fragment",
                schema: "personal",
                table: "economic_components",
                columns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "primary_source_fragment_id" },
                principalSchema: "personal",
                principalTable: "raw_printed_fragments",
                principalColumns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_economic_components_line",
                schema: "personal",
                table: "economic_components",
                columns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "line_version_id" },
                principalSchema: "personal",
                principalTable: "receipt_line_versions",
                principalColumns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_economic_components_revision",
                schema: "personal",
                table: "economic_components",
                columns: new[] { "workspace_id", "receipt_id", "revision_id" },
                principalSchema: "personal",
                principalTable: "receipt_revisions",
                principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_economic_evidence_fragment",
                schema: "personal",
                table: "economic_evidence",
                columns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "fragment_id" },
                principalSchema: "personal",
                principalTable: "raw_printed_fragments",
                principalColumns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_price_sources_line_revision",
                schema: "personal",
                table: "price_observation_sources",
                columns: new[] { "workspace_id", "receipt_id", "revision_id", "is_published_revision", "line_identity_id", "line_version_id" },
                principalSchema: "personal",
                principalTable: "receipt_line_versions",
                principalColumns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "line_identity_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_raw_printed_fragments_draft",
                schema: "personal",
                table: "raw_printed_fragments",
                columns: new[] { "workspace_id", "receipt_id", "draft_id" },
                principalSchema: "personal",
                principalTable: "receipt_drafts",
                principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_raw_printed_fragments_revision",
                schema: "personal",
                table: "raw_printed_fragments",
                columns: new[] { "workspace_id", "receipt_id", "revision_id" },
                principalSchema: "personal",
                principalTable: "receipt_revisions",
                principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_receipt_drafts_receipts_workspace_id_receipt_id",
                schema: "personal",
                table: "receipt_drafts",
                columns: new[] { "workspace_id", "receipt_id" },
                principalSchema: "personal",
                principalTable: "receipts",
                principalColumns: new[] { "workspace_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_receipt_drafts_base_revision",
                schema: "personal",
                table: "receipt_drafts",
                columns: new[] { "workspace_id", "receipt_id", "base_published_revision_id" },
                principalSchema: "personal",
                principalTable: "receipt_revisions",
                principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_receipt_line_identities_receipts_workspace_id_receipt_id",
                schema: "personal",
                table: "receipt_line_identities",
                columns: new[] { "workspace_id", "receipt_id" },
                principalSchema: "personal",
                principalTable: "receipts",
                principalColumns: new[] { "workspace_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_line_lineage_destination",
                schema: "personal",
                table: "receipt_line_lineage",
                columns: new[] { "workspace_id", "receipt_id", "revision_id", "is_published", "new_line_identity_id" },
                principalSchema: "personal",
                principalTable: "receipt_line_versions",
                principalColumns: new[] { "workspace_id", "receipt_id", "snapshot_id", "is_published", "line_identity_id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_receipt_line_versions_revision",
                schema: "personal",
                table: "receipt_line_versions",
                columns: new[] { "workspace_id", "receipt_id", "revision_id" },
                principalSchema: "personal",
                principalTable: "receipt_revisions",
                principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_receipt_payments_revision",
                schema: "personal",
                table: "receipt_payments",
                columns: new[] { "workspace_id", "receipt_id", "revision_id" },
                principalSchema: "personal",
                principalTable: "receipt_revisions",
                principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_receipt_revisions_receipts_workspace_id_receipt_id",
                schema: "personal",
                table: "receipt_revisions",
                columns: new[] { "workspace_id", "receipt_id" },
                principalSchema: "personal",
                principalTable: "receipts",
                principalColumns: new[] { "workspace_id", "id" },
                onDelete: ReferentialAction.Restrict);

            // A null allocation represents the entire fragment and overlaps every split allocation.
            migrationBuilder.Sql(
                """
                ALTER TABLE personal.economic_components
                  ADD CONSTRAINT fk_economic_components_counted_parent
                    FOREIGN KEY (workspace_id, receipt_id, snapshot_id, is_published,
                                 parent_component_id, required_parent_inclusion)
                    REFERENCES personal.economic_components
                      (workspace_id, receipt_id, snapshot_id, is_published, id, inclusion),
                  ADD CONSTRAINT ex_economic_components_counted_source
                    EXCLUDE USING gist (
                      workspace_id WITH =,
                      receipt_id WITH =,
                      snapshot_id WITH =,
                      is_published WITH =,
                      primary_source_fragment_id WITH =,
                      int8range(source_allocation::bigint, source_allocation::bigint + 1) WITH &&
                    ) WHERE (inclusion = 'Counted');
                """);

            migrationBuilder.Sql(
                """
                CREATE FUNCTION personal.reject_snapshot_update() RETURNS trigger
                LANGUAGE plpgsql AS $guard$
                BEGIN
                  RAISE EXCEPTION 'The receipt state is immutable'
                    USING ERRCODE = '23514', CONSTRAINT = TG_NAME;
                END;
                $guard$;

                CREATE TRIGGER ck_receipt_revision_immutable
                  BEFORE UPDATE ON personal.receipt_revisions
                  FOR EACH ROW EXECUTE FUNCTION personal.reject_snapshot_update();
                CREATE TRIGGER ck_receipt_lineage_immutable
                  BEFORE UPDATE ON personal.receipt_line_lineage
                  FOR EACH ROW EXECUTE FUNCTION personal.reject_snapshot_update();
                CREATE TRIGGER ck_receipt_draft_terminal
                  BEFORE UPDATE ON personal.receipt_drafts
                  FOR EACH ROW WHEN (OLD.status IN ('Published', 'Superseded', 'Cancelled'))
                  EXECUTE FUNCTION personal.reject_snapshot_update();
                CREATE TRIGGER ck_receipt_void_terminal
                  BEFORE UPDATE ON personal.receipts
                  FOR EACH ROW WHEN (OLD.status = 'Voided' AND NEW.status <> 'Voided')
                  EXECUTE FUNCTION personal.reject_snapshot_update();

                CREATE TRIGGER ck_line_versions_published
                  BEFORE UPDATE ON personal.receipt_line_versions
                  FOR EACH ROW WHEN (OLD.is_published OR NEW.is_published)
                  EXECUTE FUNCTION personal.reject_snapshot_update();
                CREATE TRIGGER ck_fragments_published
                  BEFORE UPDATE ON personal.raw_printed_fragments
                  FOR EACH ROW WHEN (OLD.is_published OR NEW.is_published)
                  EXECUTE FUNCTION personal.reject_snapshot_update();
                CREATE TRIGGER ck_economic_components_published
                  BEFORE UPDATE ON personal.economic_components
                  FOR EACH ROW WHEN (OLD.is_published OR NEW.is_published)
                  EXECUTE FUNCTION personal.reject_snapshot_update();
                CREATE TRIGGER ck_economic_evidence_published
                  BEFORE UPDATE ON personal.economic_evidence
                  FOR EACH ROW WHEN (OLD.is_published OR NEW.is_published)
                  EXECUTE FUNCTION personal.reject_snapshot_update();
                CREATE TRIGGER ck_receipt_payments_published
                  BEFORE UPDATE ON personal.receipt_payments
                  FOR EACH ROW WHEN (OLD.is_published OR NEW.is_published)
                  EXECUTE FUNCTION personal.reject_snapshot_update();
                """);

            migrationBuilder.Sql(
                """
                CREATE FUNCTION personal.check_lineage_origin() RETURNS trigger
                LANGUAGE plpgsql AS $lineage$
                BEGIN
                  IF NOT EXISTS (
                    SELECT 1
                    FROM personal.receipt_revisions revision
                    JOIN personal.receipt_line_versions origin
                      ON origin.workspace_id = revision.workspace_id
                      AND origin.receipt_id = revision.receipt_id
                      AND origin.snapshot_id = revision.previous_revision_id
                      AND origin.is_published
                    WHERE revision.workspace_id = NEW.workspace_id
                      AND revision.receipt_id = NEW.receipt_id
                      AND revision.id = NEW.revision_id
                      AND origin.line_identity_id = NEW.old_line_identity_id
                  ) THEN
                    RAISE EXCEPTION 'The lineage origin must be present in the preceding published revision'
                      USING ERRCODE = '23514', CONSTRAINT = TG_NAME;
                  END IF;
                  RETURN NEW;
                END;
                $lineage$;

                CREATE TRIGGER ck_lineage_preceding_revision
                  BEFORE INSERT ON personal.receipt_line_lineage
                  FOR EACH ROW EXECUTE FUNCTION personal.check_lineage_origin();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_workspace_accesses_asp_net_users_user_id",
                schema: "personal",
                table: "workspace_accesses");

            migrationBuilder.DropForeignKey(
                name: "fk_receipt_revisions_actor",
                schema: "personal",
                table: "receipt_revisions");

            migrationBuilder.DropForeignKey(
                name: "fk_receipts_working_draft",
                schema: "personal",
                table: "receipts");

            migrationBuilder.DropForeignKey(
                name: "fk_receipts_published_revision",
                schema: "personal",
                table: "receipts");

            migrationBuilder.DropTable(
                name: "account_grants",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "asp_net_role_claims",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "asp_net_user_claims",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "asp_net_user_logins",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "asp_net_user_roles",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "asp_net_user_tokens",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "economic_evidence",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "price_observation_sources",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "receipt_line_lineage",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "receipt_payments",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "asp_net_roles",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "economic_components",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "contribution_authorizations",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "raw_printed_fragments",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "receipt_line_versions",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "product_formats",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "receipt_line_identities",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "commercial_products",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "asp_net_users",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "workspace_accesses",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "receipt_drafts",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "receipt_revisions",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "receipts",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "stores",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "workspaces",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "retail_chains",
                schema: "catalog");

            migrationBuilder.Sql(
                """
                DROP FUNCTION personal.check_lineage_origin();
                DROP FUNCTION personal.reject_snapshot_update();
                """);
        }
    }
}

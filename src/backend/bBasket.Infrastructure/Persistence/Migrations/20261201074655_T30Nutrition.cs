using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T30Nutrition : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_review_items_type",
                schema: "catalog",
                table: "review_items");

            migrationBuilder.DropCheckConstraint(
                name: "ck_record_meta_type",
                schema: "catalog",
                table: "record_meta");

            migrationBuilder.DropCheckConstraint(
                name: "ck_catalog_proposals_type",
                schema: "personal",
                table: "catalog_proposals");

            migrationBuilder.DropCheckConstraint(
                name: "ck_catalog_proposal_bundles_needs",
                schema: "personal",
                table: "catalog_proposal_bundles");

            migrationBuilder.DropCheckConstraint(
                name: "ck_catalog_sources_type",
                schema: "personal",
                table: "catalog_contribution_sources");

            migrationBuilder.AddColumn<Guid>(
                name: "nutrition_authorization_id",
                schema: "personal",
                table: "catalog_proposal_bundles",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "nutrition_authorization_version",
                schema: "personal",
                table: "catalog_proposal_bundles",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "requires_nutrition",
                schema: "personal",
                table: "catalog_proposal_bundles",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // The computed column cannot be altered in place and the authorization foreign key depends on it: drop, re-add, restore.
            migrationBuilder.DropForeignKey(
                name: "fk_catalog_sources_authorization",
                schema: "personal",
                table: "catalog_contribution_sources");

            migrationBuilder.DropColumn(
                name: "required_authorization_type",
                schema: "personal",
                table: "catalog_contribution_sources");

            migrationBuilder.AddColumn<string>(
                name: "required_authorization_type",
                schema: "personal",
                table: "catalog_contribution_sources",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                computedColumnSql: "CASE canonical_type WHEN 'GlobalReceiptAlias' THEN 'Alias' WHEN 'NutritionProfile' THEN 'Nutrition' ELSE 'Catalog' END::varchar(24)",
                stored: true);

            migrationBuilder.AddForeignKey(
                name: "fk_catalog_sources_authorization",
                schema: "personal",
                table: "catalog_contribution_sources",
                columns: new[] { "workspace_id", "required_authorization_type", "authorization_id" },
                principalSchema: "personal",
                principalTable: "contribution_authorizations",
                principalColumns: new[] { "workspace_id", "type", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.CreateTable(
                name: "nutrition_captures",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: true),
                    proposal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    format_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    origin = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: true),
                    draft_json = table.Column<string>(type: "jsonb", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    bundle_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_nutrition_captures", x => x.id);
                    table.UniqueConstraint("ak_nutrition_capture_workspace", x => new { x.workspace_id, x.id });
                    table.CheckConstraint("ck_nutrition_captures_bundle", "status <> 'Submitted' OR bundle_id IS NOT NULL");
                    table.CheckConstraint("ck_nutrition_captures_format", "format_id IS NULL OR product_id IS NOT NULL");
                    table.CheckConstraint("ck_nutrition_captures_origin", "origin IN ('Manual', 'Photo')");
                    table.CheckConstraint("ck_nutrition_captures_status", "status IN ('Draft', 'Submitted', 'Discarded')");
                    table.CheckConstraint("ck_nutrition_captures_target", "(product_id IS NOT NULL) <> (proposal_id IS NOT NULL)");
                    table.CheckConstraint("ck_nutrition_captures_version", "version > 0");
                    table.ForeignKey(
                        name: "FK_nutrition_captures_commercial_products_product_id",
                        column: x => x.product_id,
                        principalSchema: "catalog",
                        principalTable: "commercial_products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_nutrition_captures_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalSchema: "personal",
                        principalTable: "workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_nutrition_captures_bundle",
                        columns: x => new { x.workspace_id, x.bundle_id },
                        principalSchema: "personal",
                        principalTable: "catalog_proposal_bundles",
                        principalColumns: new[] { "workspace_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_nutrition_captures_creator",
                        columns: x => new { x.workspace_id, x.created_by_user_id },
                        principalSchema: "personal",
                        principalTable: "workspace_accesses",
                        principalColumns: new[] { "workspace_id", "user_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_nutrition_captures_format",
                        columns: x => new { x.product_id, x.format_id },
                        principalSchema: "catalog",
                        principalTable: "product_formats",
                        principalColumns: new[] { "product_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_nutrition_captures_proposal",
                        columns: x => new { x.workspace_id, x.proposal_id },
                        principalSchema: "personal",
                        principalTable: "catalog_proposals",
                        principalColumns: new[] { "workspace_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "nutrition_profiles",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    format_id = table.Column<Guid>(type: "uuid", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    valid_from = table.Column<DateOnly>(type: "date", nullable: false),
                    valid_to = table.Column<DateOnly>(type: "date", nullable: true),
                    source_kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_nutrition_profiles", x => x.id);
                    table.CheckConstraint("ck_nutrition_profiles_source", "source_kind IN ('Manual', 'Photo')");
                    table.CheckConstraint("ck_nutrition_profiles_status", "status IN ('Proposed', 'Verified', 'Conflicting', 'Rejected', 'Deprecated')");
                    table.CheckConstraint("ck_nutrition_profiles_validity", "valid_to IS NULL OR valid_to >= valid_from");
                    table.CheckConstraint("ck_nutrition_profiles_version", "version > 0");
                    table.ForeignKey(
                        name: "FK_nutrition_profiles_commercial_products_product_id",
                        column: x => x.product_id,
                        principalSchema: "catalog",
                        principalTable: "commercial_products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_nutrition_profiles_product_formats_product_id_format_id",
                        columns: x => new { x.product_id, x.format_id },
                        principalSchema: "catalog",
                        principalTable: "product_formats",
                        principalColumns: new[] { "product_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "nutrition_images",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    capture_id = table.Column<Guid>(type: "uuid", nullable: false),
                    page_index = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    bytes = table.Column<long>(type: "bigint", nullable: false),
                    derived_height = table.Column<int>(type: "integer", nullable: false),
                    derived_key = table.Column<Guid>(type: "uuid", nullable: false),
                    derived_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    derived_width = table.Column<int>(type: "integer", nullable: false),
                    encoded_origin = table.Column<int>(type: "integer", nullable: false),
                    height = table.Column<int>(type: "integer", nullable: false),
                    mime_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    original_key = table.Column<Guid>(type: "uuid", nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    width = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_nutrition_images", x => x.id);
                    table.CheckConstraint("ck_nutrition_images_index", "page_index >= 0 AND page_index < 10");
                    table.ForeignKey(
                        name: "fk_nutrition_images_capture",
                        columns: x => new { x.workspace_id, x.capture_id },
                        principalSchema: "personal",
                        principalTable: "nutrition_captures",
                        principalColumns: new[] { "workspace_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "nutrition_bases",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    profile_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    base_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    base_unit = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    label = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_nutrition_bases", x => x.id);
                    table.CheckConstraint("ck_nutrition_bases_denominator", "(kind = 'Per100g' AND base_quantity = 100 AND base_unit = 'g')\nOR (kind = 'Per100ml' AND base_quantity = 100 AND base_unit = 'ml')\nOR (kind = 'Portion' AND ((base_quantity IS NULL AND base_unit IS NULL)\n    OR (base_quantity > 0 AND base_unit IN ('g', 'ml'))))");
                    table.CheckConstraint("ck_nutrition_bases_kind", "kind IN ('Per100g', 'Per100ml', 'Portion')");
                    table.ForeignKey(
                        name: "FK_nutrition_bases_nutrition_profiles_profile_id",
                        column: x => x.profile_id,
                        principalSchema: "catalog",
                        principalTable: "nutrition_profiles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "nutrition_values",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    basis_id = table.Column<Guid>(type: "uuid", nullable: false),
                    nutrient = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    value = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    bound = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    unit = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    qualifier = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    original_text = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_nutrition_values", x => x.id);
                    table.CheckConstraint("ck_nutrition_values_qualifier", "qualifier IN ('Exact', 'LessThan', 'Trace', 'Unknown')");
                    table.CheckConstraint("ck_nutrition_values_shape", "(qualifier = 'Exact' AND value IS NOT NULL AND value >= 0 AND bound IS NULL)\nOR (qualifier = 'LessThan' AND value IS NULL AND bound IS NOT NULL AND bound > 0)\nOR (qualifier IN ('Trace', 'Unknown') AND value IS NULL AND bound IS NULL)");
                    table.CheckConstraint("ck_nutrition_values_unit", "unit IN ('g', 'mg', 'ug', 'kJ', 'kcal')");
                    table.ForeignKey(
                        name: "FK_nutrition_values_nutrition_bases_basis_id",
                        column: x => x.basis_id,
                        principalSchema: "catalog",
                        principalTable: "nutrition_bases",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_review_items_type",
                schema: "catalog",
                table: "review_items",
                sql: "entity_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias', 'NutritionProfile')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_record_meta_type",
                schema: "catalog",
                table: "record_meta",
                sql: "entity_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias', 'NutritionProfile')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_catalog_proposals_type",
                schema: "personal",
                table: "catalog_proposals",
                sql: "target_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias', 'NutritionProfile')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_catalog_proposal_bundles_needs",
                schema: "personal",
                table: "catalog_proposal_bundles",
                sql: "requires_catalog OR requires_alias OR requires_nutrition");

            migrationBuilder.AddCheckConstraint(
                name: "ck_catalog_sources_type",
                schema: "personal",
                table: "catalog_contribution_sources",
                sql: "canonical_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias', 'NutritionProfile')");

            migrationBuilder.CreateIndex(
                name: "IX_nutrition_bases_profile_id_position",
                schema: "catalog",
                table: "nutrition_bases",
                columns: new[] { "profile_id", "position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_nutrition_captures_bundle",
                schema: "personal",
                table: "nutrition_captures",
                columns: new[] { "workspace_id", "bundle_id" },
                filter: "bundle_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_nutrition_captures_product",
                schema: "personal",
                table: "nutrition_captures",
                columns: new[] { "workspace_id", "product_id", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_nutrition_captures_product_id_format_id",
                schema: "personal",
                table: "nutrition_captures",
                columns: new[] { "product_id", "format_id" });

            migrationBuilder.CreateIndex(
                name: "IX_nutrition_captures_workspace_id_created_by_user_id",
                schema: "personal",
                table: "nutrition_captures",
                columns: new[] { "workspace_id", "created_by_user_id" });

            migrationBuilder.CreateIndex(
                name: "IX_nutrition_captures_workspace_id_proposal_id",
                schema: "personal",
                table: "nutrition_captures",
                columns: new[] { "workspace_id", "proposal_id" });

            migrationBuilder.CreateIndex(
                name: "IX_nutrition_images_workspace_id_capture_id_page_index",
                schema: "personal",
                table: "nutrition_images",
                columns: new[] { "workspace_id", "capture_id", "page_index" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_nutrition_profiles_product",
                schema: "catalog",
                table: "nutrition_profiles",
                columns: new[] { "product_id", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_nutrition_profiles_product_id_format_id",
                schema: "catalog",
                table: "nutrition_profiles",
                columns: new[] { "product_id", "format_id" });

            migrationBuilder.CreateIndex(
                name: "IX_nutrition_values_basis_id_nutrient_unit",
                schema: "catalog",
                table: "nutrition_values",
                columns: new[] { "basis_id", "nutrient", "unit" },
                unique: true);

            // One version number per (product, format-or-generic) series, and at most one open Verified version per series.
            migrationBuilder.Sql("""
                CREATE UNIQUE INDEX ux_nutrition_profiles_series_version ON catalog.nutrition_profiles
                    (product_id, COALESCE(format_id, '00000000-0000-0000-0000-000000000000'::uuid), version);
                CREATE UNIQUE INDEX ux_nutrition_profiles_open_verified ON catalog.nutrition_profiles
                    (product_id, COALESCE(format_id, '00000000-0000-0000-0000-000000000000'::uuid))
                    WHERE status = 'Verified' AND valid_to IS NULL;
                """);

            // Verified versions are immutable: only status and the closing of validity may change on the profile, and its
            // bases and values can neither change nor disappear. A newer version supersedes by closing valid_to.
            migrationBuilder.Sql("""
                CREATE FUNCTION catalog.nutrition_profile_guard() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF OLD.status = 'Verified' THEN
                        IF TG_OP = 'DELETE' OR NEW.id IS DISTINCT FROM OLD.id OR NEW.product_id IS DISTINCT FROM OLD.product_id
                            OR NEW.format_id IS DISTINCT FROM OLD.format_id OR NEW.version IS DISTINCT FROM OLD.version
                            OR NEW.valid_from IS DISTINCT FROM OLD.valid_from OR NEW.source_kind IS DISTINCT FROM OLD.source_kind THEN
                            RAISE EXCEPTION 'Verified nutrition profile versions are immutable' USING ERRCODE = '23514';
                        END IF;
                    END IF;
                    RETURN CASE WHEN TG_OP = 'DELETE' THEN OLD ELSE NEW END;
                END $$;
                CREATE TRIGGER trg_nutrition_profiles_guard BEFORE UPDATE OR DELETE ON catalog.nutrition_profiles
                    FOR EACH ROW EXECUTE FUNCTION catalog.nutrition_profile_guard();

                CREATE FUNCTION catalog.nutrition_basis_guard() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM catalog.nutrition_profiles WHERE id = OLD.profile_id AND status = 'Verified') THEN
                        RAISE EXCEPTION 'Verified nutrition profile versions are immutable' USING ERRCODE = '23514';
                    END IF;
                    RETURN CASE WHEN TG_OP = 'DELETE' THEN OLD ELSE NEW END;
                END $$;
                CREATE TRIGGER trg_nutrition_bases_guard BEFORE UPDATE OR DELETE ON catalog.nutrition_bases
                    FOR EACH ROW EXECUTE FUNCTION catalog.nutrition_basis_guard();

                CREATE FUNCTION catalog.nutrition_value_guard() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM catalog.nutrition_bases AS b JOIN catalog.nutrition_profiles AS p ON p.id = b.profile_id
                               WHERE b.id = OLD.basis_id AND p.status = 'Verified') THEN
                        RAISE EXCEPTION 'Verified nutrition profile versions are immutable' USING ERRCODE = '23514';
                    END IF;
                    RETURN CASE WHEN TG_OP = 'DELETE' THEN OLD ELSE NEW END;
                END $$;
                CREATE TRIGGER trg_nutrition_values_guard BEFORE UPDATE OR DELETE ON catalog.nutrition_values
                    FOR EACH ROW EXECUTE FUNCTION catalog.nutrition_value_guard();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "nutrition_images",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "nutrition_values",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "nutrition_captures",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "nutrition_bases",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "nutrition_profiles",
                schema: "catalog");

            migrationBuilder.Sql("""
                DROP FUNCTION IF EXISTS catalog.nutrition_value_guard();
                DROP FUNCTION IF EXISTS catalog.nutrition_basis_guard();
                DROP FUNCTION IF EXISTS catalog.nutrition_profile_guard();
                """);

            migrationBuilder.Sql("""
                DELETE FROM personal.catalog_contribution_sources WHERE canonical_type = 'NutritionProfile';
                DELETE FROM personal.catalog_proposals WHERE target_type = 'NutritionProfile';
                DELETE FROM personal.catalog_proposal_bundles WHERE requires_nutrition;
                DELETE FROM catalog.review_items WHERE entity_type = 'NutritionProfile';
                DELETE FROM catalog.record_meta WHERE entity_type = 'NutritionProfile';
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_review_items_type",
                schema: "catalog",
                table: "review_items");

            migrationBuilder.DropCheckConstraint(
                name: "ck_record_meta_type",
                schema: "catalog",
                table: "record_meta");

            migrationBuilder.DropCheckConstraint(
                name: "ck_catalog_proposals_type",
                schema: "personal",
                table: "catalog_proposals");

            migrationBuilder.DropCheckConstraint(
                name: "ck_catalog_proposal_bundles_needs",
                schema: "personal",
                table: "catalog_proposal_bundles");

            migrationBuilder.DropCheckConstraint(
                name: "ck_catalog_sources_type",
                schema: "personal",
                table: "catalog_contribution_sources");

            migrationBuilder.DropColumn(
                name: "nutrition_authorization_id",
                schema: "personal",
                table: "catalog_proposal_bundles");

            migrationBuilder.DropColumn(
                name: "nutrition_authorization_version",
                schema: "personal",
                table: "catalog_proposal_bundles");

            migrationBuilder.DropColumn(
                name: "requires_nutrition",
                schema: "personal",
                table: "catalog_proposal_bundles");

            // The computed column cannot be altered in place and the authorization foreign key depends on it: drop, re-add, restore.
            migrationBuilder.DropForeignKey(
                name: "fk_catalog_sources_authorization",
                schema: "personal",
                table: "catalog_contribution_sources");

            migrationBuilder.DropColumn(
                name: "required_authorization_type",
                schema: "personal",
                table: "catalog_contribution_sources");

            migrationBuilder.AddColumn<string>(
                name: "required_authorization_type",
                schema: "personal",
                table: "catalog_contribution_sources",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                computedColumnSql: "CASE canonical_type WHEN 'GlobalReceiptAlias' THEN 'Alias' ELSE 'Catalog' END::varchar(24)",
                stored: true);

            migrationBuilder.AddForeignKey(
                name: "fk_catalog_sources_authorization",
                schema: "personal",
                table: "catalog_contribution_sources",
                columns: new[] { "workspace_id", "required_authorization_type", "authorization_id" },
                principalSchema: "personal",
                principalTable: "contribution_authorizations",
                principalColumns: new[] { "workspace_id", "type", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddCheckConstraint(
                name: "ck_review_items_type",
                schema: "catalog",
                table: "review_items",
                sql: "entity_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_record_meta_type",
                schema: "catalog",
                table: "record_meta",
                sql: "entity_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_catalog_proposals_type",
                schema: "personal",
                table: "catalog_proposals",
                sql: "target_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_catalog_proposal_bundles_needs",
                schema: "personal",
                table: "catalog_proposal_bundles",
                sql: "requires_catalog OR requires_alias");

            migrationBuilder.AddCheckConstraint(
                name: "ck_catalog_sources_type",
                schema: "personal",
                table: "catalog_contribution_sources",
                sql: "canonical_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias')");
        }
    }
}

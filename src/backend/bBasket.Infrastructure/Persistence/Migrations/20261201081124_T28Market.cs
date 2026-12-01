using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T28Market : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_price_sources_pending",
                schema: "personal",
                table: "price_observation_sources");

            // Sources recorded before the projection used a placeholder rule: the same (revision, line) keeps its single source
            // under the real rule version (price-norm-v1 + eligibility-v1), re-evaluated by the backfill.
            migrationBuilder.Sql("UPDATE personal.price_observation_sources SET rule_version = 'price-norm-v1+eligibility-v1' WHERE rule_version = 'price-rule-v1'");

            migrationBuilder.EnsureSchema(
                name: "pricing");

            migrationBuilder.AddColumn<Guid>(
                name: "observation_id",
                schema: "personal",
                table: "price_observation_sources",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "price_observations",
                schema: "pricing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    format_id = table.Column<Guid>(type: "uuid", nullable: true),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    local_day = table.Column<DateOnly>(type: "date", nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    sale_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    sale_unit = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    printed_unit_price = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    market_comparable_amount = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    unit_sale_price = table.Column<decimal>(type: "numeric(24,10)", precision: 24, scale: 10, nullable: false),
                    attribution_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    promotion_kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    normalized_value = table.Column<decimal>(type: "numeric(24,10)", precision: 24, scale: 10, nullable: false),
                    basis = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    denominator = table.Column<decimal>(type: "numeric(24,10)", precision: 24, scale: 10, nullable: false),
                    denominator_unit = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    physical_total_quantity = table.Column<decimal>(type: "numeric(24,10)", precision: 24, scale: 10, nullable: true),
                    format_net_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    format_net_unit = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    format_drained_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    format_drained_unit = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    format_pack_count = table.Column<int>(type: "integer", nullable: true),
                    format_quantity_per_piece = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    format_per_piece_unit = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    derivation_rule_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    quality_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_price_observations", x => x.id);
                    table.CheckConstraint("ck_price_observations_amounts", "sale_quantity > 0 AND market_comparable_amount > 0 AND unit_sale_price > 0 AND normalized_value > 0 AND denominator > 0 AND (printed_unit_price IS NULL OR printed_unit_price >= 0) AND (physical_total_quantity IS NULL OR physical_total_quantity > 0)");
                    table.CheckConstraint("ck_price_observations_attribution", "attribution_status IN ('Documented', 'PersonalDiscountSeparated') AND (promotion_kind <> 'Personal' OR attribution_status = 'PersonalDiscountSeparated')");
                    table.CheckConstraint("ck_price_observations_basis", "(basis = 'Pack' AND denominator_unit = 'Pack' AND physical_total_quantity IS NULL AND quality_status = 'PackPrice') OR (basis <> 'Pack' AND denominator_unit <> 'Pack' AND physical_total_quantity = denominator AND quality_status = 'Normalized')");
                    table.CheckConstraint("ck_price_observations_currency", "currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_price_observations_promotion", "promotion_kind IN ('Regular', 'GeneralPromotion', 'Personal')");
                    table.CheckConstraint("ck_price_observations_rule", "btrim(derivation_rule_version) <> ''");
                    table.ForeignKey(
                        name: "fk_price_observations_format",
                        columns: x => new { x.product_id, x.format_id },
                        principalSchema: "catalog",
                        principalTable: "product_formats",
                        principalColumns: new[] { "product_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_price_observations_product",
                        column: x => x.product_id,
                        principalSchema: "catalog",
                        principalTable: "commercial_products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_price_observations_store",
                        column: x => x.store_id,
                        principalSchema: "catalog",
                        principalTable: "stores",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_price_sources_line_version",
                schema: "personal",
                table: "price_observation_sources",
                column: "line_version_id");

            migrationBuilder.CreateIndex(
                name: "ix_price_sources_workspace_status",
                schema: "personal",
                table: "price_observation_sources",
                columns: new[] { "workspace_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ux_price_sources_observation",
                schema: "personal",
                table: "price_observation_sources",
                column: "observation_id",
                unique: true,
                filter: "observation_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_price_sources_published_line",
                schema: "personal",
                table: "price_observation_sources",
                columns: new[] { "workspace_id", "receipt_id", "line_identity_id" },
                unique: true,
                filter: "status = 'Published'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_price_sources_pending",
                schema: "personal",
                table: "price_observation_sources",
                sql: "status IN ('PendingIdentity', 'PendingAuthorization', 'PendingReview', 'Published', 'Ineligible', 'Withdrawn')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_price_sources_published",
                schema: "personal",
                table: "price_observation_sources",
                sql: "status <> 'Published' OR (observation_id IS NOT NULL AND authorization_id IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_price_observations_format_basis",
                schema: "pricing",
                table: "price_observations",
                columns: new[] { "format_id", "basis" },
                filter: "is_active AND format_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_price_observations_product_day",
                schema: "pricing",
                table: "price_observations",
                columns: new[] { "product_id", "local_day" },
                filter: "is_active");

            migrationBuilder.CreateIndex(
                name: "IX_price_observations_product_id_format_id",
                schema: "pricing",
                table: "price_observations",
                columns: new[] { "product_id", "format_id" });

            migrationBuilder.CreateIndex(
                name: "ix_price_observations_store_day",
                schema: "pricing",
                table: "price_observations",
                columns: new[] { "store_id", "local_day" },
                filter: "is_active");

            migrationBuilder.AddForeignKey(
                name: "fk_price_sources_observation",
                schema: "personal",
                table: "price_observation_sources",
                column: "observation_id",
                principalSchema: "pricing",
                principalTable: "price_observations",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Existing Compose volumes already have the restricted runtime role. The new schema must be granted by this migration.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'basket_runtime') THEN
                        GRANT USAGE ON SCHEMA pricing TO basket_runtime;
                        GRANT SELECT, INSERT, UPDATE ON pricing.price_observations TO basket_runtime;
                    END IF;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The old model has no Published state: shared prices go with the table, their sources return to review.
            migrationBuilder.Sql("UPDATE personal.price_observation_sources SET status = 'PendingReview', reason = 'MarketDerivationPending', observation_id = NULL WHERE status = 'Published' OR observation_id IS NOT NULL");
            migrationBuilder.Sql("UPDATE personal.price_observation_sources SET rule_version = 'price-rule-v1' WHERE rule_version = 'price-norm-v1+eligibility-v1'");

            migrationBuilder.DropForeignKey(
                name: "fk_price_sources_observation",
                schema: "personal",
                table: "price_observation_sources");

            migrationBuilder.DropTable(
                name: "price_observations",
                schema: "pricing");

            migrationBuilder.DropIndex(
                name: "ix_price_sources_line_version",
                schema: "personal",
                table: "price_observation_sources");

            migrationBuilder.DropIndex(
                name: "ix_price_sources_workspace_status",
                schema: "personal",
                table: "price_observation_sources");

            migrationBuilder.DropIndex(
                name: "ux_price_sources_observation",
                schema: "personal",
                table: "price_observation_sources");

            migrationBuilder.DropIndex(
                name: "ux_price_sources_published_line",
                schema: "personal",
                table: "price_observation_sources");

            migrationBuilder.DropCheckConstraint(
                name: "ck_price_sources_pending",
                schema: "personal",
                table: "price_observation_sources");

            migrationBuilder.DropCheckConstraint(
                name: "ck_price_sources_published",
                schema: "personal",
                table: "price_observation_sources");

            migrationBuilder.DropColumn(
                name: "observation_id",
                schema: "personal",
                table: "price_observation_sources");

            migrationBuilder.AddCheckConstraint(
                name: "ck_price_sources_pending",
                schema: "personal",
                table: "price_observation_sources",
                sql: "status IN ('PendingIdentity', 'PendingAuthorization', 'PendingReview', 'Ineligible', 'Withdrawn')");
        }
    }
}

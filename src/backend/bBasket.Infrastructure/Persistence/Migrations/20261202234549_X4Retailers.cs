using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class X4Retailers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_stores_verified_code",
                schema: "catalog",
                table: "stores");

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
                name: "ck_catalog_sources_type",
                schema: "personal",
                table: "catalog_contribution_sources");

            migrationBuilder.AddColumn<string>(
                name: "address_normalizer_version",
                schema: "catalog",
                table: "stores",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                schema: "catalog",
                table: "stores",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Verified");

            migrationBuilder.AddColumn<string>(
                name: "normalized_name",
                schema: "catalog",
                table: "retailer_legal_entities",
                type: "character varying(240)",
                maxLength: 240,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                schema: "catalog",
                table: "retailer_legal_entities",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Verified");

            migrationBuilder.AddColumn<string>(
                name: "normalized_name",
                schema: "catalog",
                table: "retail_chains",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                schema: "catalog",
                table: "retail_chains",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Verified");

            migrationBuilder.AddColumn<string>(
                name: "etag",
                schema: "personal",
                table: "catalog_operations",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            // Upgrade of the released schema: every existing chain and legal entity was curator-written (Verified); a store keeps its
            // released is_verified meaning. The temporary defaults only fill existing rows: new rows always carry an explicit status.
            // Persisted keys that SQL cannot compute (normalized names, address-norm-v1) are filled by RetailerKeyBackfill on --migrate.
            migrationBuilder.Sql("UPDATE catalog.stores SET status = 'Proposed' WHERE NOT is_verified;");
            migrationBuilder.Sql("ALTER TABLE catalog.stores ALTER COLUMN status DROP DEFAULT;");
            migrationBuilder.Sql("ALTER TABLE catalog.retailer_legal_entities ALTER COLUMN status DROP DEFAULT;");
            migrationBuilder.Sql("ALTER TABLE catalog.retail_chains ALTER COLUMN status DROP DEFAULT;");

            migrationBuilder.CreateIndex(
                name: "ix_stores_address_trgm",
                schema: "catalog",
                table: "stores",
                column: "normalized_address")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_stores_status",
                schema: "catalog",
                table: "stores",
                sql: "status IN ('Proposed', 'Verified', 'Conflicting', 'Deprecated')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stores_status_verified",
                schema: "catalog",
                table: "stores",
                sql: "is_verified = (status = 'Verified')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stores_verified_code",
                schema: "catalog",
                table: "stores",
                sql: "verified_store_code IS NULL OR (status <> 'Proposed' AND btrim(verified_store_code) <> '')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_review_items_type",
                schema: "catalog",
                table: "review_items",
                sql: "entity_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias', 'NutritionProfile', 'RetailChain', 'RetailerLegalEntity', 'Store')");

            migrationBuilder.CreateIndex(
                name: "IX_retailer_legal_entities_country_normalized_name",
                schema: "catalog",
                table: "retailer_legal_entities",
                columns: new[] { "country", "normalized_name" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_retailer_legal_entities_status",
                schema: "catalog",
                table: "retailer_legal_entities",
                sql: "status IN ('Verified', 'Conflicting', 'Deprecated')");

            migrationBuilder.CreateIndex(
                name: "ux_retail_chains_country_normalized_name",
                schema: "catalog",
                table: "retail_chains",
                columns: new[] { "country", "normalized_name" },
                unique: true,
                filter: "normalized_name IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_retail_chains_status",
                schema: "catalog",
                table: "retail_chains",
                sql: "status IN ('Verified', 'Conflicting', 'Deprecated')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_record_meta_type",
                schema: "catalog",
                table: "record_meta",
                sql: "entity_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias', 'NutritionProfile', 'RetailChain', 'RetailerLegalEntity', 'Store')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_catalog_proposals_type",
                schema: "personal",
                table: "catalog_proposals",
                sql: "target_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias', 'NutritionProfile', 'RetailChain', 'RetailerLegalEntity', 'Store')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_catalog_sources_type",
                schema: "personal",
                table: "catalog_contribution_sources",
                sql: "canonical_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias', 'NutritionProfile', 'RetailChain', 'RetailerLegalEntity', 'Store')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_stores_address_trgm",
                schema: "catalog",
                table: "stores");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stores_status",
                schema: "catalog",
                table: "stores");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stores_status_verified",
                schema: "catalog",
                table: "stores");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stores_verified_code",
                schema: "catalog",
                table: "stores");

            migrationBuilder.DropCheckConstraint(
                name: "ck_review_items_type",
                schema: "catalog",
                table: "review_items");

            migrationBuilder.DropIndex(
                name: "IX_retailer_legal_entities_country_normalized_name",
                schema: "catalog",
                table: "retailer_legal_entities");

            migrationBuilder.DropCheckConstraint(
                name: "ck_retailer_legal_entities_status",
                schema: "catalog",
                table: "retailer_legal_entities");

            migrationBuilder.DropIndex(
                name: "ux_retail_chains_country_normalized_name",
                schema: "catalog",
                table: "retail_chains");

            migrationBuilder.DropCheckConstraint(
                name: "ck_retail_chains_status",
                schema: "catalog",
                table: "retail_chains");

            migrationBuilder.DropCheckConstraint(
                name: "ck_record_meta_type",
                schema: "catalog",
                table: "record_meta");

            migrationBuilder.DropCheckConstraint(
                name: "ck_catalog_proposals_type",
                schema: "personal",
                table: "catalog_proposals");

            migrationBuilder.DropCheckConstraint(
                name: "ck_catalog_sources_type",
                schema: "personal",
                table: "catalog_contribution_sources");

            migrationBuilder.DropColumn(
                name: "address_normalizer_version",
                schema: "catalog",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "status",
                schema: "catalog",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "normalized_name",
                schema: "catalog",
                table: "retailer_legal_entities");

            migrationBuilder.DropColumn(
                name: "status",
                schema: "catalog",
                table: "retailer_legal_entities");

            migrationBuilder.DropColumn(
                name: "normalized_name",
                schema: "catalog",
                table: "retail_chains");

            migrationBuilder.DropColumn(
                name: "status",
                schema: "catalog",
                table: "retail_chains");

            migrationBuilder.DropColumn(
                name: "etag",
                schema: "personal",
                table: "catalog_operations");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stores_verified_code",
                schema: "catalog",
                table: "stores",
                sql: "verified_store_code IS NULL OR (is_verified AND btrim(verified_store_code) <> '')");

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
                name: "ck_catalog_sources_type",
                schema: "personal",
                table: "catalog_contribution_sources",
                sql: "canonical_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias', 'NutritionProfile')");
        }
    }
}

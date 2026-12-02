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

            migrationBuilder.CreateIndex(
                name: "ix_stores_address_trgm",
                schema: "catalog",
                table: "stores",
                column: "normalized_address")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_review_items_type",
                schema: "catalog",
                table: "review_items",
                sql: "entity_type IN ('Brand', 'MerchandiseProduct', 'CommercialProduct', 'ProductFormat', 'ProductIdentifier', 'GlobalReceiptAlias', 'NutritionProfile', 'RetailChain', 'RetailerLegalEntity', 'Store')");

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

            migrationBuilder.DropColumn(
                name: "address_normalizer_version",
                schema: "catalog",
                table: "stores");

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

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T19Retailers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "country",
                schema: "catalog",
                table: "stores",
                type: "character varying(2)",
                maxLength: 2,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "legal_entity_id",
                schema: "catalog",
                table: "stores",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "normalized_address",
                schema: "catalog",
                table: "stores",
                type: "character varying(400)",
                maxLength: 400,
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "aliases",
                schema: "catalog",
                table: "retail_chains",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");

            // Backfill rows that predate T19: a store inherits its chain country; the address key is a
            // best-effort ASCII fold (the API recomputes it with accent removal on write).
            migrationBuilder.Sql("""
                UPDATE catalog.stores AS s SET country = c.country FROM catalog.retail_chains AS c WHERE c.id = s.chain_id;
                UPDATE catalog.stores SET normalized_address =
                    NULLIF(btrim(regexp_replace(upper(address), '[^[:alnum:]]+', ' ', 'g')), '') WHERE address IS NOT NULL;
                ALTER TABLE catalog.stores ALTER COLUMN country DROP DEFAULT;
                """);

            migrationBuilder.CreateTable(
                name: "retailer_legal_entities",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_name = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: false),
                    country = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    vat_number = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_retailer_legal_entities", x => x.id);
                    table.CheckConstraint("ck_retailer_legal_entities_country", "country ~ '^[A-Z]{2}$'");
                    table.CheckConstraint("ck_retailer_legal_entities_vat", "vat_number IS NULL OR vat_number ~ '^[A-Z0-9]{2,20}$'");
                });

            migrationBuilder.CreateIndex(
                name: "IX_stores_chain_id_normalized_address",
                schema: "catalog",
                table: "stores",
                columns: new[] { "chain_id", "normalized_address" });

            migrationBuilder.CreateIndex(
                name: "IX_stores_legal_entity_id",
                schema: "catalog",
                table: "stores",
                column: "legal_entity_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stores_country",
                schema: "catalog",
                table: "stores",
                sql: "country ~ '^[A-Z]{2}$'");

            migrationBuilder.CreateIndex(
                name: "IX_retailer_legal_entities_country_vat_number",
                schema: "catalog",
                table: "retailer_legal_entities",
                columns: new[] { "country", "vat_number" },
                unique: true,
                filter: "vat_number IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_stores_retailer_legal_entities_legal_entity_id",
                schema: "catalog",
                table: "stores",
                column: "legal_entity_id",
                principalSchema: "catalog",
                principalTable: "retailer_legal_entities",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_stores_retailer_legal_entities_legal_entity_id",
                schema: "catalog",
                table: "stores");

            migrationBuilder.DropTable(
                name: "retailer_legal_entities",
                schema: "catalog");

            migrationBuilder.DropIndex(
                name: "IX_stores_chain_id_normalized_address",
                schema: "catalog",
                table: "stores");

            migrationBuilder.DropIndex(
                name: "IX_stores_legal_entity_id",
                schema: "catalog",
                table: "stores");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stores_country",
                schema: "catalog",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "country",
                schema: "catalog",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "legal_entity_id",
                schema: "catalog",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "normalized_address",
                schema: "catalog",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "aliases",
                schema: "catalog",
                table: "retail_chains");
        }
    }
}

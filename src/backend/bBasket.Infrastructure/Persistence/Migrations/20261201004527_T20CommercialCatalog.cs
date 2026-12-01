using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T20CommercialCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "drained_quantity",
                schema: "catalog",
                table: "product_formats",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "drained_unit",
                schema: "catalog",
                table: "product_formats",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "pack_count",
                schema: "catalog",
                table: "product_formats",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "quantity_per_piece",
                schema: "catalog",
                table: "product_formats",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                schema: "catalog",
                table: "product_formats",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "brand_id",
                schema: "catalog",
                table: "commercial_products",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "merchandise_product_id",
                schema: "catalog",
                table: "commercial_products",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "normalized_name",
                schema: "catalog",
                table: "commercial_products",
                type: "character varying(240)",
                maxLength: 240,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "redirect_id",
                schema: "catalog",
                table: "commercial_products",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                schema: "catalog",
                table: "commercial_products",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "variant",
                schema: "catalog",
                table: "commercial_products",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            // Backfill: the legacy boolean becomes the status text; the boolean is then dropped.
            migrationBuilder.Sql("""
                UPDATE catalog.commercial_products SET status = CASE WHEN is_verified THEN 'Verified' ELSE 'Proposed' END,
                    normalized_name = COALESCE(NULLIF(btrim(regexp_replace(upper(canonical_name), '[^[:alnum:]]+', ' ', 'g')), ''), '-');
                UPDATE catalog.product_formats SET status = CASE WHEN is_verified THEN 'Verified' ELSE 'Proposed' END;
                """);
            migrationBuilder.DropColumn(name: "is_verified", schema: "catalog", table: "product_formats");
            migrationBuilder.DropColumn(name: "is_verified", schema: "catalog", table: "commercial_products");

            migrationBuilder.CreateTable(
                name: "brands",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    normalized_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    country = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    aliases = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_brands", x => x.id);
                    table.CheckConstraint("ck_brands_status", "status IN ('Proposed', 'Verified', 'Conflicting', 'Rejected', 'Deprecated')");
                });

            migrationBuilder.CreateTable(
                name: "merchandise_categories",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    slug = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    normalized_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    synonyms = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_merchandise_categories", x => x.id);
                    table.CheckConstraint("ck_merchandise_categories_status", "status IN ('Proposed', 'Verified', 'Conflicting', 'Rejected', 'Deprecated')");
                    table.ForeignKey(
                        name: "FK_merchandise_categories_merchandise_categories_parent_id",
                        column: x => x.parent_id,
                        principalSchema: "catalog",
                        principalTable: "merchandise_categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "product_identifiers",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    format_id = table.Column<Guid>(type: "uuid", nullable: true),
                    gtin = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    valid_from = table.Column<DateOnly>(type: "date", nullable: false),
                    valid_to = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_product_identifiers", x => x.id);
                    table.CheckConstraint("ck_product_identifiers_gtin", "gtin ~ '^[0-9]{14}$'");
                    table.CheckConstraint("ck_product_identifiers_status", "status IN ('Proposed', 'Verified', 'Conflicting', 'Rejected', 'Deprecated')");
                    table.CheckConstraint("ck_product_identifiers_validity", "valid_to IS NULL OR valid_from < valid_to");
                    table.ForeignKey(
                        name: "FK_product_identifiers_commercial_products_product_id",
                        column: x => x.product_id,
                        principalSchema: "catalog",
                        principalTable: "commercial_products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_product_identifiers_product_formats_product_id_format_id",
                        columns: x => new { x.product_id, x.format_id },
                        principalSchema: "catalog",
                        principalTable: "product_formats",
                        principalColumns: new[] { "product_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "retailer_product_codes",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    chain_id = table.Column<Guid>(type: "uuid", nullable: false),
                    store_id = table.Column<Guid>(type: "uuid", nullable: true),
                    printed_code = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    format_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    valid_from = table.Column<DateOnly>(type: "date", nullable: false),
                    valid_to = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_retailer_product_codes", x => x.id);
                    table.CheckConstraint("ck_retailer_product_codes_code", "btrim(printed_code) <> ''");
                    table.CheckConstraint("ck_retailer_product_codes_status", "status IN ('Proposed', 'Verified', 'Conflicting', 'Rejected', 'Deprecated')");
                    table.CheckConstraint("ck_retailer_product_codes_validity", "valid_to IS NULL OR valid_from < valid_to");
                    table.ForeignKey(
                        name: "FK_retailer_product_codes_commercial_products_product_id",
                        column: x => x.product_id,
                        principalSchema: "catalog",
                        principalTable: "commercial_products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_retailer_product_codes_product_formats_product_id_format_id",
                        columns: x => new { x.product_id, x.format_id },
                        principalSchema: "catalog",
                        principalTable: "product_formats",
                        principalColumns: new[] { "product_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_retailer_product_codes_retail_chains_chain_id",
                        column: x => x.chain_id,
                        principalSchema: "catalog",
                        principalTable: "retail_chains",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_retailer_product_codes_stores_chain_id_store_id",
                        columns: x => new { x.chain_id, x.store_id },
                        principalSchema: "catalog",
                        principalTable: "stores",
                        principalColumns: new[] { "chain_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "merchandise_products",
                schema: "catalog",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    category_id = table.Column<Guid>(type: "uuid", nullable: false),
                    canonical_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    normalized_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    synonyms = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    preferred_comparison_basis = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_merchandise_products", x => x.id);
                    table.CheckConstraint("ck_merchandise_products_basis", "preferred_comparison_basis IN ('Unknown', 'PerKg', 'PerLiter', 'PerPiece')");
                    table.CheckConstraint("ck_merchandise_products_status", "status IN ('Proposed', 'Verified', 'Conflicting', 'Rejected', 'Deprecated')");
                    table.ForeignKey(
                        name: "FK_merchandise_products_merchandise_categories_category_id",
                        column: x => x.category_id,
                        principalSchema: "catalog",
                        principalTable: "merchandise_categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_product_formats_drained",
                schema: "catalog",
                table: "product_formats",
                sql: "(drained_quantity IS NULL AND drained_unit IS NULL) OR (drained_quantity IS NOT NULL AND drained_quantity > 0 AND drained_unit IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_product_formats_pack",
                schema: "catalog",
                table: "product_formats",
                sql: "(pack_count IS NULL OR pack_count > 0) AND (quantity_per_piece IS NULL OR quantity_per_piece > 0)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_product_formats_status",
                schema: "catalog",
                table: "product_formats",
                sql: "status IN ('Proposed', 'Verified', 'Conflicting', 'Rejected', 'Deprecated')");

            migrationBuilder.CreateIndex(
                name: "IX_commercial_products_brand_id",
                schema: "catalog",
                table: "commercial_products",
                column: "brand_id");

            migrationBuilder.CreateIndex(
                name: "IX_commercial_products_merchandise_product_id",
                schema: "catalog",
                table: "commercial_products",
                column: "merchandise_product_id");

            migrationBuilder.CreateIndex(
                name: "IX_commercial_products_normalized_name",
                schema: "catalog",
                table: "commercial_products",
                column: "normalized_name");

            migrationBuilder.CreateIndex(
                name: "IX_commercial_products_redirect_id",
                schema: "catalog",
                table: "commercial_products",
                column: "redirect_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_commercial_products_status",
                schema: "catalog",
                table: "commercial_products",
                sql: "status IN ('Proposed', 'Verified', 'Conflicting', 'Rejected', 'Deprecated')");

            migrationBuilder.CreateIndex(
                name: "IX_brands_normalized_name",
                schema: "catalog",
                table: "brands",
                column: "normalized_name");

            migrationBuilder.CreateIndex(
                name: "IX_merchandise_categories_parent_id_normalized_name",
                schema: "catalog",
                table: "merchandise_categories",
                columns: new[] { "parent_id", "normalized_name" },
                unique: true,
                filter: "parent_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_merchandise_categories_root_normalized_name",
                schema: "catalog",
                table: "merchandise_categories",
                column: "normalized_name",
                unique: true,
                filter: "parent_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_merchandise_categories_slug",
                schema: "catalog",
                table: "merchandise_categories",
                column: "slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_merchandise_products_category_id_normalized_name",
                schema: "catalog",
                table: "merchandise_products",
                columns: new[] { "category_id", "normalized_name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_product_identifiers_gtin",
                schema: "catalog",
                table: "product_identifiers",
                column: "gtin");

            migrationBuilder.CreateIndex(
                name: "IX_product_identifiers_product_id",
                schema: "catalog",
                table: "product_identifiers",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "IX_product_identifiers_product_id_format_id",
                schema: "catalog",
                table: "product_identifiers",
                columns: new[] { "product_id", "format_id" });

            migrationBuilder.CreateIndex(
                name: "IX_retailer_product_codes_chain_id_printed_code",
                schema: "catalog",
                table: "retailer_product_codes",
                columns: new[] { "chain_id", "printed_code" });

            migrationBuilder.CreateIndex(
                name: "IX_retailer_product_codes_chain_id_store_id",
                schema: "catalog",
                table: "retailer_product_codes",
                columns: new[] { "chain_id", "store_id" });

            migrationBuilder.CreateIndex(
                name: "IX_retailer_product_codes_product_id",
                schema: "catalog",
                table: "retailer_product_codes",
                column: "product_id");

            migrationBuilder.CreateIndex(
                name: "IX_retailer_product_codes_product_id_format_id",
                schema: "catalog",
                table: "retailer_product_codes",
                columns: new[] { "product_id", "format_id" });

            migrationBuilder.AddForeignKey(
                name: "FK_commercial_products_brands_brand_id",
                schema: "catalog",
                table: "commercial_products",
                column: "brand_id",
                principalSchema: "catalog",
                principalTable: "brands",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_commercial_products_commercial_products_redirect_id",
                schema: "catalog",
                table: "commercial_products",
                column: "redirect_id",
                principalSchema: "catalog",
                principalTable: "commercial_products",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_commercial_products_merchandise_products_merchandise_produc~",
                schema: "catalog",
                table: "commercial_products",
                column: "merchandise_product_id",
                principalSchema: "catalog",
                principalTable: "merchandise_products",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Immutable formats: a changed pack is a new format version; only validity and status may change.
            migrationBuilder.Sql("""
                CREATE FUNCTION catalog.product_formats_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW.product_id IS DISTINCT FROM OLD.product_id OR NEW.version IS DISTINCT FROM OLD.version
                        OR NEW.net_quantity IS DISTINCT FROM OLD.net_quantity OR NEW.net_unit IS DISTINCT FROM OLD.net_unit
                        OR NEW.drained_quantity IS DISTINCT FROM OLD.drained_quantity OR NEW.drained_unit IS DISTINCT FROM OLD.drained_unit
                        OR NEW.pack_count IS DISTINCT FROM OLD.pack_count OR NEW.quantity_per_piece IS DISTINCT FROM OLD.quantity_per_piece
                        OR NEW.sale_unit IS DISTINCT FROM OLD.sale_unit OR NEW.valid_from IS DISTINCT FROM OLD.valid_from THEN
                        RAISE EXCEPTION 'product format is immutable; create a new format version' USING ERRCODE = 'integrity_constraint_violation';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER trg_product_formats_immutable BEFORE UPDATE ON catalog.product_formats
                    FOR EACH ROW EXECUTE FUNCTION catalog.product_formats_immutable();
                """);

            // One active verified GTIN: verified identifiers of the same GTIN cannot overlap in validity.
            migrationBuilder.Sql("""
                ALTER TABLE catalog.product_identifiers ADD CONSTRAINT ex_product_identifiers_verified_gtin
                    EXCLUDE USING gist (gtin WITH =, daterange(valid_from, valid_to, '[)') WITH &&) WHERE (status = 'Verified');
                ALTER TABLE catalog.retailer_product_codes ADD CONSTRAINT ex_retailer_product_codes_verified_scope
                    EXCLUDE USING gist (chain_id WITH =, (COALESCE(store_id, '00000000-0000-0000-0000-000000000000'::uuid)) WITH =,
                        printed_code WITH =, daterange(valid_from, valid_to, '[)') WITH &&) WHERE (status = 'Verified');
                """);

            // Seed it-taxonomy-v1: minimal Italian taxonomy, Verified, fixed ids. "Unclassified" is a NULL category.
            migrationBuilder.Sql("""
                INSERT INTO catalog.merchandise_categories (id, parent_id, name, slug, normalized_name, synonyms, status) VALUES
                ('c0000000-0000-4000-8000-000000000001', NULL, 'Alimentari', 'alimentari', 'ALIMENTARI', '{}', 'Verified'),
                ('c0000000-0000-4000-8000-000000000002', NULL, 'Non alimentari', 'non-alimentari', 'NON ALIMENTARI', '{}', 'Verified'),
                ('c0000000-0000-4000-8000-000000000011', 'c0000000-0000-4000-8000-000000000001', 'Conserve', 'conserve', 'CONSERVE', '{}', 'Verified'),
                ('c0000000-0000-4000-8000-000000000012', 'c0000000-0000-4000-8000-000000000001', 'Pasta e riso', 'pasta-e-riso', 'PASTA E RISO', '{}', 'Verified'),
                ('c0000000-0000-4000-8000-000000000013', 'c0000000-0000-4000-8000-000000000001', 'Latticini e uova', 'latticini-e-uova', 'LATTICINI E UOVA', '{}', 'Verified'),
                ('c0000000-0000-4000-8000-000000000014', 'c0000000-0000-4000-8000-000000000001', 'Bevande', 'bevande', 'BEVANDE', '{}', 'Verified'),
                ('c0000000-0000-4000-8000-000000000015', 'c0000000-0000-4000-8000-000000000001', 'Frutta e verdura', 'frutta-e-verdura', 'FRUTTA E VERDURA', '{}', 'Verified'),
                ('c0000000-0000-4000-8000-000000000016', 'c0000000-0000-4000-8000-000000000001', 'Pane e prodotti da forno', 'pane-e-prodotti-da-forno', 'PANE E PRODOTTI DA FORNO', '{}', 'Verified'),
                ('c0000000-0000-4000-8000-000000000017', 'c0000000-0000-4000-8000-000000000001', 'Carne e pesce', 'carne-e-pesce', 'CARNE E PESCE', '{}', 'Verified'),
                ('c0000000-0000-4000-8000-000000000018', 'c0000000-0000-4000-8000-000000000001', 'Surgelati', 'surgelati', 'SURGELATI', '{}', 'Verified'),
                ('c0000000-0000-4000-8000-000000000019', 'c0000000-0000-4000-8000-000000000001', 'Dolci e snack', 'dolci-e-snack', 'DOLCI E SNACK', '{}', 'Verified'),
                ('c0000000-0000-4000-8000-000000000021', 'c0000000-0000-4000-8000-000000000002', 'Igiene personale', 'igiene-personale', 'IGIENE PERSONALE', '{}', 'Verified'),
                ('c0000000-0000-4000-8000-000000000022', 'c0000000-0000-4000-8000-000000000002', 'Pulizia casa', 'pulizia-casa', 'PULIZIA CASA', '{}', 'Verified');
                INSERT INTO catalog.merchandise_products (id, category_id, canonical_name, normalized_name, synonyms, preferred_comparison_basis, status) VALUES
                ('d0000000-0000-4000-8000-000000000001', 'c0000000-0000-4000-8000-000000000011', 'Pomodori pelati', 'POMODORI PELATI', '{"PELATI"}', 'PerKg', 'Verified');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(name: "is_verified", schema: "catalog", table: "product_formats", type: "boolean", nullable: false, defaultValue: false);
            migrationBuilder.AddColumn<bool>(name: "is_verified", schema: "catalog", table: "commercial_products", type: "boolean", nullable: false, defaultValue: false);
            migrationBuilder.Sql("""
                UPDATE catalog.commercial_products SET is_verified = (status = 'Verified');
                UPDATE catalog.product_formats SET is_verified = (status = 'Verified');
                DROP TRIGGER IF EXISTS trg_product_formats_immutable ON catalog.product_formats;
                DROP FUNCTION IF EXISTS catalog.product_formats_immutable();
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_commercial_products_brands_brand_id",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.DropForeignKey(
                name: "FK_commercial_products_commercial_products_redirect_id",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.DropForeignKey(
                name: "FK_commercial_products_merchandise_products_merchandise_produc~",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.DropTable(
                name: "brands",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "merchandise_products",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "product_identifiers",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "retailer_product_codes",
                schema: "catalog");

            migrationBuilder.DropTable(
                name: "merchandise_categories",
                schema: "catalog");

            migrationBuilder.DropCheckConstraint(
                name: "ck_product_formats_drained",
                schema: "catalog",
                table: "product_formats");

            migrationBuilder.DropCheckConstraint(
                name: "ck_product_formats_pack",
                schema: "catalog",
                table: "product_formats");

            migrationBuilder.DropCheckConstraint(
                name: "ck_product_formats_status",
                schema: "catalog",
                table: "product_formats");

            migrationBuilder.DropIndex(
                name: "IX_commercial_products_brand_id",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.DropIndex(
                name: "IX_commercial_products_merchandise_product_id",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.DropIndex(
                name: "IX_commercial_products_normalized_name",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.DropIndex(
                name: "IX_commercial_products_redirect_id",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.DropCheckConstraint(
                name: "ck_commercial_products_status",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.DropColumn(
                name: "drained_quantity",
                schema: "catalog",
                table: "product_formats");

            migrationBuilder.DropColumn(
                name: "drained_unit",
                schema: "catalog",
                table: "product_formats");

            migrationBuilder.DropColumn(
                name: "pack_count",
                schema: "catalog",
                table: "product_formats");

            migrationBuilder.DropColumn(
                name: "quantity_per_piece",
                schema: "catalog",
                table: "product_formats");

            migrationBuilder.DropColumn(
                name: "status",
                schema: "catalog",
                table: "product_formats");

            migrationBuilder.DropColumn(
                name: "brand_id",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.DropColumn(
                name: "merchandise_product_id",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.DropColumn(
                name: "normalized_name",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.DropColumn(
                name: "redirect_id",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.DropColumn(
                name: "status",
                schema: "catalog",
                table: "commercial_products");

            migrationBuilder.DropColumn(
                name: "variant",
                schema: "catalog",
                table: "commercial_products");


        }
    }
}

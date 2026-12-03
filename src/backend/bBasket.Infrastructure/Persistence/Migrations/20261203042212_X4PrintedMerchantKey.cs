using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class X4PrintedMerchantKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "printed_merchant_key",
                schema: "personal",
                table: "receipt_revisions",
                type: "character varying(700)",
                maxLength: 700,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "printed_merchant_key_version",
                schema: "personal",
                table: "receipt_revisions",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_receipt_revisions_printed_merchant_key",
                schema: "personal",
                table: "receipt_revisions",
                columns: new[] { "workspace_id", "printed_merchant_key" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_receipt_revisions_printed_merchant_key",
                schema: "personal",
                table: "receipt_revisions",
                sql: "printed_merchant_key IS NULL OR (printed_merchant_key_version IS NOT NULL AND starts_with(printed_merchant_key, printed_merchant_key_version || ':'))");

            // A published revision stays immutable. The single exception is its derived printed merchant key, written once per key
            // version (at publication, or by the --migrate backfill for older revisions): every other column must be unchanged and the
            // version must change, so a key is never rewritten silently within a version.
            migrationBuilder.Sql("""
                CREATE FUNCTION personal.guard_receipt_revision_update() RETURNS trigger
                LANGUAGE plpgsql AS $guard$
                BEGIN
                  IF NEW.printed_merchant_key_version IS NOT NULL
                     AND NEW.printed_merchant_key_version IS DISTINCT FROM OLD.printed_merchant_key_version
                     AND (to_jsonb(NEW) - 'printed_merchant_key' - 'printed_merchant_key_version')
                         = (to_jsonb(OLD) - 'printed_merchant_key' - 'printed_merchant_key_version') THEN
                    RETURN NEW;
                  END IF;
                  RAISE EXCEPTION 'The receipt state is immutable'
                    USING ERRCODE = '23514', CONSTRAINT = TG_NAME;
                END;
                $guard$;

                DROP TRIGGER ck_receipt_revision_immutable ON personal.receipt_revisions;
                CREATE TRIGGER ck_receipt_revision_immutable
                  BEFORE UPDATE ON personal.receipt_revisions
                  FOR EACH ROW EXECUTE FUNCTION personal.guard_receipt_revision_update();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER ck_receipt_revision_immutable ON personal.receipt_revisions;
                CREATE TRIGGER ck_receipt_revision_immutable
                  BEFORE UPDATE ON personal.receipt_revisions
                  FOR EACH ROW EXECUTE FUNCTION personal.reject_snapshot_update();
                DROP FUNCTION personal.guard_receipt_revision_update();
                """);

            migrationBuilder.DropIndex(
                name: "ix_receipt_revisions_printed_merchant_key",
                schema: "personal",
                table: "receipt_revisions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_receipt_revisions_printed_merchant_key",
                schema: "personal",
                table: "receipt_revisions");

            migrationBuilder.DropColumn(
                name: "printed_merchant_key",
                schema: "personal",
                table: "receipt_revisions");

            migrationBuilder.DropColumn(
                name: "printed_merchant_key_version",
                schema: "personal",
                table: "receipt_revisions");
        }
    }
}

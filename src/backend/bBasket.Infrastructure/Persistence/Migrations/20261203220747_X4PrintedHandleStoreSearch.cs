using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class X4PrintedHandleStoreSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_receipt_revisions_printed_merchant_key",
                schema: "personal",
                table: "receipt_revisions");

            migrationBuilder.AddColumn<string>(
                name: "search_text",
                schema: "catalog",
                table: "stores",
                type: "character varying(700)",
                maxLength: 700,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "search_text_version",
                schema: "catalog",
                table: "stores",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "printed_merchant_handle",
                schema: "personal",
                table: "receipt_revisions",
                type: "character varying(22)",
                maxLength: 22,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_stores_search_text_trgm",
                schema: "catalog",
                table: "stores",
                column: "search_text")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "ix_receipt_revisions_printed_merchant_handle",
                schema: "personal",
                table: "receipt_revisions",
                columns: new[] { "workspace_id", "printed_merchant_handle" });

            // Revisions already keyed by X4PrintedMerchantKey get their handle here, with the formula of
            // PrintedMerchantKey.Handle: base64url(SHA-256("<workspace id>|<key>")) truncated to 128 bits. Revisions without a key
            // version get key and handle together from the --migrate backfill. The guard is off only for this derived column.
            migrationBuilder.Sql("""
                ALTER TABLE personal.receipt_revisions DISABLE TRIGGER ck_receipt_revision_immutable;
                UPDATE personal.receipt_revisions
                SET printed_merchant_handle = rtrim(translate(encode(substring(
                        sha256(convert_to(workspace_id::text || '|' || printed_merchant_key, 'UTF8')) FROM 1 FOR 16), 'base64'), '+/', '-_'), '=')
                WHERE printed_merchant_key IS NOT NULL;
                ALTER TABLE personal.receipt_revisions ENABLE TRIGGER ck_receipt_revision_immutable;
                """);

            // A published revision stays immutable. The single exception is its derived printed merchant key with its handle, written
            // for a strictly higher key version than the stored one (or the first time): a key is never rewritten within its version
            // and never goes back to an older one.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION personal.guard_receipt_revision_update() RETURNS trigger
                LANGUAGE plpgsql AS $guard$
                DECLARE
                  new_version integer;
                  old_version integer;
                BEGIN
                  IF NEW.printed_merchant_key_version ~ '^pmk[1-9][0-9]{0,3}$' THEN
                    new_version := substring(NEW.printed_merchant_key_version FROM 4)::integer;
                    old_version := CASE WHEN OLD.printed_merchant_key_version ~ '^pmk[1-9][0-9]{0,3}$'
                      THEN substring(OLD.printed_merchant_key_version FROM 4)::integer ELSE 0 END;
                    IF (OLD.printed_merchant_key_version IS NULL OR new_version > old_version)
                       AND (to_jsonb(NEW) - 'printed_merchant_key' - 'printed_merchant_key_version' - 'printed_merchant_handle')
                           = (to_jsonb(OLD) - 'printed_merchant_key' - 'printed_merchant_key_version' - 'printed_merchant_handle') THEN
                      RETURN NEW;
                    END IF;
                  END IF;
                  RAISE EXCEPTION 'The receipt state is immutable'
                    USING ERRCODE = '23514', CONSTRAINT = TG_NAME;
                END;
                $guard$;
                """);

            migrationBuilder.AddCheckConstraint(
                name: "ck_receipt_revisions_printed_merchant_handle",
                schema: "personal",
                table: "receipt_revisions",
                sql: "(printed_merchant_key IS NULL) = (printed_merchant_handle IS NULL) AND (printed_merchant_handle IS NULL OR printed_merchant_handle ~ '^[A-Za-z0-9_-]{22}$')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_receipt_revisions_printed_merchant_key_version",
                schema: "personal",
                table: "receipt_revisions",
                sql: "printed_merchant_key_version IS NULL OR printed_merchant_key_version ~ '^pmk[1-9][0-9]{0,3}$'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The guard of X4PrintedMerchantKey (any different version, no handle column).
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION personal.guard_receipt_revision_update() RETURNS trigger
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
                """);

            migrationBuilder.DropIndex(
                name: "ix_stores_search_text_trgm",
                schema: "catalog",
                table: "stores");

            migrationBuilder.DropIndex(
                name: "ix_receipt_revisions_printed_merchant_handle",
                schema: "personal",
                table: "receipt_revisions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_receipt_revisions_printed_merchant_handle",
                schema: "personal",
                table: "receipt_revisions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_receipt_revisions_printed_merchant_key_version",
                schema: "personal",
                table: "receipt_revisions");

            migrationBuilder.DropColumn(
                name: "search_text",
                schema: "catalog",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "search_text_version",
                schema: "catalog",
                table: "stores");

            migrationBuilder.DropColumn(
                name: "printed_merchant_handle",
                schema: "personal",
                table: "receipt_revisions");

            migrationBuilder.CreateIndex(
                name: "ix_receipt_revisions_printed_merchant_key",
                schema: "personal",
                table: "receipt_revisions",
                columns: new[] { "workspace_id", "printed_merchant_key" });
        }
    }
}

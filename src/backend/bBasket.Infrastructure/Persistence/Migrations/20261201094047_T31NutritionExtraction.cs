using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T31NutritionExtraction : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_nutrition_captures_target",
                schema: "personal",
                table: "nutrition_captures");

            migrationBuilder.DropCheckConstraint(
                name: "ck_nutrition_bases_denominator",
                schema: "catalog",
                table: "nutrition_bases");

            migrationBuilder.DropCheckConstraint(
                name: "ck_nutrition_bases_kind",
                schema: "catalog",
                table: "nutrition_bases");

            migrationBuilder.AlterColumn<string>(
                name: "kind",
                schema: "catalog",
                table: "nutrition_bases",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(12)",
                oldMaxLength: 12);

            migrationBuilder.CreateTable(
                name: "nutrition_jobs",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    capture_id = table.Column<Guid>(type: "uuid", nullable: false),
                    capture_version = table.Column<long>(type: "bigint", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    configuration_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    attempt = table.Column<int>(type: "integer", nullable: false),
                    dispatch_generation = table.Column<long>(type: "bigint", nullable: false),
                    execution_generation = table.Column<long>(type: "bigint", nullable: false),
                    call_budget = table.Column<int>(type: "integer", nullable: false),
                    calls_used = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    deadline_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    idempotency_key_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    payload_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    report_json = table.Column<string>(type: "jsonb", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_nutrition_jobs", x => x.id);
                    table.CheckConstraint("ck_nutrition_jobs_counters", "attempt BETWEEN 1 AND 3 AND capture_version > 0 AND dispatch_generation > 0 AND execution_generation >= 0 AND calls_used BETWEEN 0 AND call_budget AND call_budget BETWEEN 1 AND 8");
                    table.CheckConstraint("ck_nutrition_jobs_due", "(status IN ('Queued', 'RetryScheduled') AND next_attempt_at IS NOT NULL)\nOR (status IN ('Running', 'Succeeded', 'Failed', 'Cancelled') AND next_attempt_at IS NULL)");
                    table.ForeignKey(
                        name: "fk_nutrition_jobs_actor",
                        columns: x => new { x.workspace_id, x.requested_by_user_id },
                        principalSchema: "personal",
                        principalTable: "workspace_accesses",
                        principalColumns: new[] { "workspace_id", "user_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_nutrition_jobs_capture",
                        columns: x => new { x.workspace_id, x.capture_id },
                        principalSchema: "personal",
                        principalTable: "nutrition_captures",
                        principalColumns: new[] { "workspace_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_nutrition_captures_target",
                schema: "personal",
                table: "nutrition_captures",
                sql: "((product_id IS NOT NULL) <> (proposal_id IS NOT NULL))\nOR (origin = 'Photo' AND status <> 'Submitted' AND product_id IS NULL AND proposal_id IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_nutrition_bases_denominator",
                schema: "catalog",
                table: "nutrition_bases",
                sql: "(kind IN ('Per100g', 'Per100gDrained') AND base_quantity = 100 AND base_unit = 'g')\nOR (kind = 'Per100ml' AND base_quantity = 100 AND base_unit = 'ml')\nOR (kind = 'Portion' AND ((base_quantity IS NULL AND base_unit IS NULL)\n    OR (base_quantity > 0 AND base_unit IN ('g', 'ml'))))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_nutrition_bases_kind",
                schema: "catalog",
                table: "nutrition_bases",
                sql: "kind IN ('Per100g', 'Per100ml', 'Portion', 'Per100gDrained')");

            migrationBuilder.CreateIndex(
                name: "IX_nutrition_jobs_status_next_attempt_at_id",
                schema: "personal",
                table: "nutrition_jobs",
                columns: new[] { "status", "next_attempt_at", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_nutrition_jobs_workspace_id_capture_id",
                schema: "personal",
                table: "nutrition_jobs",
                columns: new[] { "workspace_id", "capture_id" });

            migrationBuilder.CreateIndex(
                name: "ux_nutrition_jobs_capture",
                schema: "personal",
                table: "nutrition_jobs",
                column: "capture_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_nutrition_jobs_idempotency",
                schema: "personal",
                table: "nutrition_jobs",
                columns: new[] { "workspace_id", "requested_by_user_id", "idempotency_key_hash" },
                unique: true);

            // Approval inserts the children while the new profile is Proposed and verifies it in the same transaction.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION catalog.nutrition_profile_guard() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF OLD.status <> 'Proposed' THEN
                        IF TG_OP = 'DELETE' OR NEW.status = 'Proposed' OR NEW.id IS DISTINCT FROM OLD.id
                            OR NEW.product_id IS DISTINCT FROM OLD.product_id OR NEW.format_id IS DISTINCT FROM OLD.format_id
                            OR NEW.version IS DISTINCT FROM OLD.version OR NEW.valid_from IS DISTINCT FROM OLD.valid_from
                            OR NEW.source_kind IS DISTINCT FROM OLD.source_kind THEN
                            RAISE EXCEPTION 'Published nutrition profile versions are immutable' USING ERRCODE = '23514';
                        END IF;
                    END IF;
                    RETURN CASE WHEN TG_OP = 'DELETE' THEN OLD ELSE NEW END;
                END $$;

                CREATE FUNCTION catalog.nutrition_require_editable(profile uuid) RETURNS void LANGUAGE plpgsql AS $$
                DECLARE parent_status text;
                BEGIN
                    SELECT status INTO parent_status FROM catalog.nutrition_profiles WHERE id = profile FOR SHARE;
                    IF FOUND AND parent_status <> 'Proposed' THEN
                        RAISE EXCEPTION 'Published nutrition profile versions are immutable' USING ERRCODE = '23514';
                    END IF;
                END $$;

                CREATE OR REPLACE FUNCTION catalog.nutrition_basis_guard() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP <> 'INSERT' THEN
                        PERFORM catalog.nutrition_require_editable(OLD.profile_id);
                    END IF;
                    IF TG_OP <> 'DELETE' AND (TG_OP = 'INSERT' OR NEW.profile_id IS DISTINCT FROM OLD.profile_id) THEN
                        PERFORM catalog.nutrition_require_editable(NEW.profile_id);
                    END IF;
                    RETURN CASE WHEN TG_OP = 'DELETE' THEN OLD ELSE NEW END;
                END $$;
                DROP TRIGGER trg_nutrition_bases_guard ON catalog.nutrition_bases;
                CREATE TRIGGER trg_nutrition_bases_guard BEFORE INSERT OR UPDATE OR DELETE ON catalog.nutrition_bases
                    FOR EACH ROW EXECUTE FUNCTION catalog.nutrition_basis_guard();

                CREATE OR REPLACE FUNCTION catalog.nutrition_value_guard() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP <> 'INSERT' THEN
                        PERFORM catalog.nutrition_require_editable(profile_id)
                        FROM catalog.nutrition_bases WHERE id = OLD.basis_id FOR SHARE;
                    END IF;
                    IF TG_OP <> 'DELETE' AND (TG_OP = 'INSERT' OR NEW.basis_id IS DISTINCT FROM OLD.basis_id) THEN
                        PERFORM catalog.nutrition_require_editable(profile_id)
                        FROM catalog.nutrition_bases WHERE id = NEW.basis_id FOR SHARE;
                    END IF;
                    RETURN CASE WHEN TG_OP = 'DELETE' THEN OLD ELSE NEW END;
                END $$;
                DROP TRIGGER trg_nutrition_values_guard ON catalog.nutrition_values;
                CREATE TRIGGER trg_nutrition_values_guard BEFORE INSERT OR UPDATE OR DELETE ON catalog.nutrition_values
                    FOR EACH ROW EXECUTE FUNCTION catalog.nutrition_value_guard();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION catalog.nutrition_profile_guard() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF OLD.status = 'Verified' AND (TG_OP = 'DELETE' OR NEW.id IS DISTINCT FROM OLD.id
                            OR NEW.product_id IS DISTINCT FROM OLD.product_id OR NEW.format_id IS DISTINCT FROM OLD.format_id
                            OR NEW.version IS DISTINCT FROM OLD.version OR NEW.valid_from IS DISTINCT FROM OLD.valid_from
                            OR NEW.source_kind IS DISTINCT FROM OLD.source_kind) THEN
                        RAISE EXCEPTION 'Verified nutrition profile versions are immutable' USING ERRCODE = '23514';
                    END IF;
                    RETURN CASE WHEN TG_OP = 'DELETE' THEN OLD ELSE NEW END;
                END $$;
                CREATE OR REPLACE FUNCTION catalog.nutrition_basis_guard() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM catalog.nutrition_profiles WHERE id = OLD.profile_id AND status = 'Verified') THEN
                        RAISE EXCEPTION 'Verified nutrition profile versions are immutable' USING ERRCODE = '23514';
                    END IF;
                    RETURN CASE WHEN TG_OP = 'DELETE' THEN OLD ELSE NEW END;
                END $$;
                DROP TRIGGER trg_nutrition_bases_guard ON catalog.nutrition_bases;
                CREATE TRIGGER trg_nutrition_bases_guard BEFORE UPDATE OR DELETE ON catalog.nutrition_bases
                    FOR EACH ROW EXECUTE FUNCTION catalog.nutrition_basis_guard();

                CREATE OR REPLACE FUNCTION catalog.nutrition_value_guard() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM catalog.nutrition_bases AS b JOIN catalog.nutrition_profiles AS p ON p.id = b.profile_id
                               WHERE b.id = OLD.basis_id AND p.status = 'Verified') THEN
                        RAISE EXCEPTION 'Verified nutrition profile versions are immutable' USING ERRCODE = '23514';
                    END IF;
                    RETURN CASE WHEN TG_OP = 'DELETE' THEN OLD ELSE NEW END;
                END $$;
                DROP TRIGGER trg_nutrition_values_guard ON catalog.nutrition_values;
                CREATE TRIGGER trg_nutrition_values_guard BEFORE UPDATE OR DELETE ON catalog.nutrition_values
                    FOR EACH ROW EXECUTE FUNCTION catalog.nutrition_value_guard();
                DROP FUNCTION catalog.nutrition_require_editable(uuid);
                """);

            migrationBuilder.DropTable(
                name: "nutrition_jobs",
                schema: "personal");

            migrationBuilder.DropCheckConstraint(
                name: "ck_nutrition_captures_target",
                schema: "personal",
                table: "nutrition_captures");

            migrationBuilder.DropCheckConstraint(
                name: "ck_nutrition_bases_denominator",
                schema: "catalog",
                table: "nutrition_bases");

            migrationBuilder.DropCheckConstraint(
                name: "ck_nutrition_bases_kind",
                schema: "catalog",
                table: "nutrition_bases");

            migrationBuilder.AlterColumn<string>(
                name: "kind",
                schema: "catalog",
                table: "nutrition_bases",
                type: "character varying(12)",
                maxLength: 12,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16);

            migrationBuilder.AddCheckConstraint(
                name: "ck_nutrition_captures_target",
                schema: "personal",
                table: "nutrition_captures",
                sql: "(product_id IS NOT NULL) <> (proposal_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_nutrition_bases_denominator",
                schema: "catalog",
                table: "nutrition_bases",
                sql: "(kind = 'Per100g' AND base_quantity = 100 AND base_unit = 'g')\nOR (kind = 'Per100ml' AND base_quantity = 100 AND base_unit = 'ml')\nOR (kind = 'Portion' AND ((base_quantity IS NULL AND base_unit IS NULL)\n    OR (base_quantity > 0 AND base_unit IN ('g', 'ml'))))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_nutrition_bases_kind",
                schema: "catalog",
                table: "nutrition_bases",
                sql: "kind IN ('Per100g', 'Per100ml', 'Portion')");
        }
    }
}

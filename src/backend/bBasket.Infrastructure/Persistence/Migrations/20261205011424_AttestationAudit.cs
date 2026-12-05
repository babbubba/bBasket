using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AttestationAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "receipt_amount_attestation_audit",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_version = table.Column<long>(type: "bigint", nullable: false),
                    line_identity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    decision = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_amount_attestation_audit", x => x.id);
                    table.CheckConstraint("ck_receipt_amount_attestation_audit_decision", "decision IN ('Attested')");
                    table.CheckConstraint("ck_receipt_amount_attestation_audit_version", "draft_version > 0");
                    table.ForeignKey(
                        name: "fk_receipt_amount_attestation_audit_actor",
                        columns: x => new { x.workspace_id, x.actor_id },
                        principalSchema: "personal",
                        principalTable: "workspace_accesses",
                        principalColumns: new[] { "workspace_id", "user_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_receipt_amount_attestation_audit_draft",
                        columns: x => new { x.workspace_id, x.receipt_id, x.draft_id },
                        principalSchema: "personal",
                        principalTable: "receipt_drafts",
                        principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_receipt_amount_attestation_audit_revision",
                        columns: x => new { x.workspace_id, x.receipt_id, x.revision_id },
                        principalSchema: "personal",
                        principalTable: "receipt_revisions",
                        principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_amount_attestation_audit_workspace_id_actor_id",
                schema: "personal",
                table: "receipt_amount_attestation_audit",
                columns: new[] { "workspace_id", "actor_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_amount_attestation_audit_workspace_id_receipt_id_dr~",
                schema: "personal",
                table: "receipt_amount_attestation_audit",
                columns: new[] { "workspace_id", "receipt_id", "draft_id", "draft_version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_receipt_amount_attestation_audit_workspace_id_receipt_id_re~",
                schema: "personal",
                table: "receipt_amount_attestation_audit",
                columns: new[] { "workspace_id", "receipt_id", "revision_id" });

            // Same guard as the other personal audits (existing function), with one exception: the single NULL -> revision link.
            migrationBuilder.Sql("""
                CREATE TRIGGER ck_receipt_amount_attestation_audit_immutable
                BEFORE UPDATE ON personal.receipt_amount_attestation_audit
                FOR EACH ROW WHEN (OLD.revision_id IS NOT NULL OR
                    (OLD.id, OLD.workspace_id, OLD.receipt_id, OLD.draft_id, OLD.draft_version, OLD.line_identity_id, OLD.actor_id, OLD.decision, OLD.created_at)
                    IS DISTINCT FROM
                    (NEW.id, NEW.workspace_id, NEW.receipt_id, NEW.draft_id, NEW.draft_version, NEW.line_identity_id, NEW.actor_id, NEW.decision, NEW.created_at))
                EXECUTE FUNCTION personal.reject_snapshot_update();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "receipt_amount_attestation_audit",
                schema: "personal");
        }
    }
}

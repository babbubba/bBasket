using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EvExtractionDiagnostics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "receipt_extraction_diagnostic_access",
                schema: "processing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    artifact_id = table.Column<Guid>(type: "uuid", nullable: true),
                    action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_extraction_diagnostic_access", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "receipt_extraction_diagnostics",
                schema: "processing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt = table.Column<int>(type: "integer", nullable: false),
                    page_index = table.Column<int>(type: "integer", nullable: false),
                    segment_index = table.Column<int>(type: "integer", nullable: false),
                    tile_index = table.Column<int>(type: "integer", nullable: true),
                    stage = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    object_key = table.Column<Guid>(type: "uuid", nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    bytes = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_extraction_diagnostics", x => x.id);
                    table.CheckConstraint("ck_receipt_extraction_diagnostics_size", "bytes >= 0 AND expires_at > created_at");
                });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_extraction_diagnostic_access_workspace_id_job_id_cr~",
                schema: "processing",
                table: "receipt_extraction_diagnostic_access",
                columns: new[] { "workspace_id", "job_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_extraction_diagnostics_expires_at",
                schema: "processing",
                table: "receipt_extraction_diagnostics",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "IX_receipt_extraction_diagnostics_workspace_id_job_id_created_~",
                schema: "processing",
                table: "receipt_extraction_diagnostics",
                columns: new[] { "workspace_id", "job_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_extraction_diagnostics_workspace_id_object_key",
                schema: "processing",
                table: "receipt_extraction_diagnostics",
                columns: new[] { "workspace_id", "object_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "receipt_extraction_diagnostic_access",
                schema: "processing");

            migrationBuilder.DropTable(
                name: "receipt_extraction_diagnostics",
                schema: "processing");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T14ReceiptExtraction : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "AK_jobs_workspace_id_receipt_id_draft_id_id",
                schema: "processing",
                table: "jobs",
                columns: new[] { "workspace_id", "receipt_id", "draft_id", "id" });

            migrationBuilder.CreateTable(
                name: "receipt_draft_extractions",
                schema: "personal",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: false),
                    applied_draft_version = table.Column<long>(type: "bigint", nullable: false),
                    coverage_complete = table.Column<bool>(type: "boolean", nullable: false),
                    review_json = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_draft_extractions", x => new { x.workspace_id, x.job_id });
                    table.CheckConstraint("ck_receipt_extraction_draft_version", "applied_draft_version > 0");
                    table.ForeignKey(
                        name: "FK_receipt_draft_extractions_jobs_workspace_id_receipt_id_draf~",
                        columns: x => new { x.workspace_id, x.receipt_id, x.draft_id, x.job_id },
                        principalSchema: "processing",
                        principalTable: "jobs",
                        principalColumns: new[] { "workspace_id", "receipt_id", "draft_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "receipt_extraction_segments",
                schema: "processing",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    page_index = table.Column<int>(type: "integer", nullable: false),
                    segment_index = table.Column<int>(type: "integer", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: false),
                    parsed_json = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_extraction_segments", x => new { x.workspace_id, x.job_id, x.page_index, x.segment_index });
                    table.CheckConstraint("ck_receipt_extraction_segment_position", "page_index >= 0 AND segment_index >= 0");
                    table.ForeignKey(
                        name: "FK_receipt_extraction_segments_jobs_workspace_id_receipt_id_dr~",
                        columns: x => new { x.workspace_id, x.receipt_id, x.draft_id, x.job_id },
                        principalSchema: "processing",
                        principalTable: "jobs",
                        principalColumns: new[] { "workspace_id", "receipt_id", "draft_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_draft_extractions_workspace_id_draft_id_applied_dra~",
                schema: "personal",
                table: "receipt_draft_extractions",
                columns: new[] { "workspace_id", "draft_id", "applied_draft_version" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_draft_extractions_workspace_id_receipt_id_draft_id_~",
                schema: "personal",
                table: "receipt_draft_extractions",
                columns: new[] { "workspace_id", "receipt_id", "draft_id", "job_id" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_extraction_segments_workspace_id_receipt_id_draft_i~",
                schema: "processing",
                table: "receipt_extraction_segments",
                columns: new[] { "workspace_id", "receipt_id", "draft_id", "job_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "receipt_draft_extractions",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "receipt_extraction_segments",
                schema: "processing");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_jobs_workspace_id_receipt_id_draft_id_id",
                schema: "processing",
                table: "jobs");
        }
    }
}

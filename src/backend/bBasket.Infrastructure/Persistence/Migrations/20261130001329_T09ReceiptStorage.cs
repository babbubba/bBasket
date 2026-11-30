using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T09ReceiptStorage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "receipt_images",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: false),
                    page_index = table.Column<int>(type: "integer", nullable: false),
                    bytes = table.Column<long>(type: "bigint", nullable: false),
                    derived_height = table.Column<int>(type: "integer", nullable: false),
                    derived_key = table.Column<Guid>(type: "uuid", nullable: false),
                    derived_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    derived_width = table.Column<int>(type: "integer", nullable: false),
                    encoded_origin = table.Column<int>(type: "integer", nullable: false),
                    height = table.Column<int>(type: "integer", nullable: false),
                    mime_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    original_key = table.Column<Guid>(type: "uuid", nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    width = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_images", x => x.id);
                    table.CheckConstraint("ck_receipt_image_index", "page_index >= 0 AND page_index < 10");
                    table.ForeignKey(
                        name: "FK_receipt_images_receipt_drafts_workspace_id_receipt_id_draft~",
                        columns: x => new { x.workspace_id, x.receipt_id, x.draft_id },
                        principalSchema: "personal",
                        principalTable: "receipt_drafts",
                        principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "receipt_uploads",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    idempotency_key_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: true),
                    draft_id = table.Column<Guid>(type: "uuid", nullable: true),
                    expected_draft_version = table.Column<long>(type: "bigint", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_uploads", x => x.id);
                    table.UniqueConstraint("AK_receipt_uploads_workspace_id_id", x => new { x.workspace_id, x.id });
                    table.CheckConstraint("ck_receipt_upload_target", "(receipt_id IS NULL AND draft_id IS NULL AND expected_draft_version IS NULL)\nOR (receipt_id IS NOT NULL AND draft_id IS NOT NULL AND expected_draft_version > 0\n    AND expected_draft_version IS NOT NULL)");
                    table.CheckConstraint("ck_receipt_upload_version", "version > 0");
                    table.ForeignKey(
                        name: "FK_receipt_uploads_receipt_drafts_workspace_id_receipt_id_draf~",
                        columns: x => new { x.workspace_id, x.receipt_id, x.draft_id },
                        principalSchema: "personal",
                        principalTable: "receipt_drafts",
                        principalColumns: new[] { "workspace_id", "receipt_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_receipt_uploads_workspace_accesses_workspace_id_actor_id",
                        columns: x => new { x.workspace_id, x.actor_id },
                        principalSchema: "personal",
                        principalTable: "workspace_accesses",
                        principalColumns: new[] { "workspace_id", "user_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "receipt_upload_pages",
                schema: "personal",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    upload_id = table.Column<Guid>(type: "uuid", nullable: false),
                    page_index = table.Column<int>(type: "integer", nullable: false),
                    bytes = table.Column<long>(type: "bigint", nullable: false),
                    derived_height = table.Column<int>(type: "integer", nullable: false),
                    derived_key = table.Column<Guid>(type: "uuid", nullable: false),
                    derived_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    derived_width = table.Column<int>(type: "integer", nullable: false),
                    encoded_origin = table.Column<int>(type: "integer", nullable: false),
                    height = table.Column<int>(type: "integer", nullable: false),
                    mime_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    original_key = table.Column<Guid>(type: "uuid", nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    width = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_upload_pages", x => new { x.workspace_id, x.upload_id, x.page_index });
                    table.CheckConstraint("ck_receipt_upload_page_index", "page_index >= 0 AND page_index < 10");
                    table.ForeignKey(
                        name: "FK_receipt_upload_pages_receipt_uploads_workspace_id_upload_id",
                        columns: x => new { x.workspace_id, x.upload_id },
                        principalSchema: "personal",
                        principalTable: "receipt_uploads",
                        principalColumns: new[] { "workspace_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_images_workspace_id_receipt_id_draft_id_page_index",
                schema: "personal",
                table: "receipt_images",
                columns: new[] { "workspace_id", "receipt_id", "draft_id", "page_index" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_receipt_uploads_expires_at_status",
                schema: "personal",
                table: "receipt_uploads",
                columns: new[] { "expires_at", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_uploads_workspace_id_actor_id_idempotency_key_hash",
                schema: "personal",
                table: "receipt_uploads",
                columns: new[] { "workspace_id", "actor_id", "idempotency_key_hash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_receipt_uploads_workspace_id_receipt_id_draft_id",
                schema: "personal",
                table: "receipt_uploads",
                columns: new[] { "workspace_id", "receipt_id", "draft_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "receipt_images",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "receipt_upload_pages",
                schema: "personal");

            migrationBuilder.DropTable(
                name: "receipt_uploads",
                schema: "personal");
        }
    }
}

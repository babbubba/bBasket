using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GeoPageGeometry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "receipt_page_geometries",
                schema: "personal",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    derived_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    geometry_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    reason = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: true),
                    derivative_width = table.Column<int>(type: "integer", nullable: false),
                    derivative_height = table.Column<int>(type: "integer", nullable: false),
                    normalized_key = table.Column<Guid>(type: "uuid", nullable: true),
                    normalized_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    normalized_bytes = table.Column<long>(type: "bigint", nullable: true),
                    normalized_width = table.Column<int>(type: "integer", nullable: true),
                    normalized_height = table.Column<int>(type: "integer", nullable: true),
                    to_normalized = table.Column<double[]>(type: "double precision[]", nullable: true),
                    to_derivative = table.Column<double[]>(type: "double precision[]", nullable: true),
                    details_json = table.Column<string>(type: "jsonb", nullable: false),
                    row_detector_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    rows_json = table.Column<string>(type: "jsonb", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_receipt_page_geometries", x => x.id);
                    table.CheckConstraint("ck_receipt_page_geometry_applied", "(status = 'Applied' AND reason IS NULL AND normalized_key IS NOT NULL AND normalized_sha256 IS NOT NULL\n    AND normalized_bytes > 0 AND normalized_width > 0 AND normalized_height > 0\n    AND cardinality(to_normalized) = 9 AND cardinality(to_derivative) = 9)\nOR (status <> 'Applied' AND reason IS NOT NULL AND normalized_key IS NULL AND normalized_sha256 IS NULL\n    AND normalized_bytes IS NULL AND normalized_width IS NULL AND normalized_height IS NULL\n    AND to_normalized IS NULL AND to_derivative IS NULL)");
                    table.CheckConstraint("ck_receipt_page_geometry_size", "derivative_width > 0 AND derivative_height > 0");
                    table.CheckConstraint("ck_receipt_page_geometry_status", "status IN ('Applied', 'Skipped', 'Rejected')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_receipt_page_geometries_workspace_id_derived_sha256_geometr~",
                schema: "personal",
                table: "receipt_page_geometries",
                columns: new[] { "workspace_id", "derived_sha256", "geometry_version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_receipt_page_geometries_workspace_id_normalized_key",
                schema: "personal",
                table: "receipt_page_geometries",
                columns: new[] { "workspace_id", "normalized_key" },
                unique: true,
                filter: "normalized_key IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "receipt_page_geometries",
                schema: "personal");
        }
    }
}

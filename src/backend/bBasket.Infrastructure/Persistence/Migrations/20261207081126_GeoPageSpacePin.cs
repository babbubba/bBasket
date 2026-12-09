using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GeoPageSpacePin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "page_space_json",
                schema: "processing",
                table: "jobs",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "page_space_json",
                schema: "processing",
                table: "jobs");
        }
    }
}

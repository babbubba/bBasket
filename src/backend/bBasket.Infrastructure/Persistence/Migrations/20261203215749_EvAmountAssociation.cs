using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EvAmountAssociation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "amount_association",
                schema: "personal",
                table: "receipt_line_versions",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "NotAssessed");

            migrationBuilder.AddCheckConstraint(
                name: "ck_line_versions_amount_association",
                schema: "personal",
                table: "receipt_line_versions",
                sql: "amount_association IN ('NotAssessed', 'Verified', 'Unverified', 'Conflict', 'Manual', 'Attested')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_line_versions_amount_association",
                schema: "personal",
                table: "receipt_line_versions");

            migrationBuilder.DropColumn(
                name: "amount_association",
                schema: "personal",
                table: "receipt_line_versions");
        }
    }
}

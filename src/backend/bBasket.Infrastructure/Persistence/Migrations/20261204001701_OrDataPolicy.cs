using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OrDataPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "data_policy",
                schema: "processing",
                table: "ai_usage_calls",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "data_mode",
                schema: "processing",
                table: "ai_provider_settings",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "protected");

            migrationBuilder.AddCheckConstraint(
                name: "ck_ai_usage_calls_data_policy",
                schema: "processing",
                table: "ai_usage_calls",
                sql: "data_policy IS NULL OR data_policy IN ('protected', 'permissive')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_ai_provider_settings_data_mode",
                schema: "processing",
                table: "ai_provider_settings",
                sql: "data_mode IN ('protected', 'permissive') AND (data_mode = 'protected' OR provider = 'OpenRouter')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_ai_usage_calls_data_policy",
                schema: "processing",
                table: "ai_usage_calls");

            migrationBuilder.DropCheckConstraint(
                name: "ck_ai_provider_settings_data_mode",
                schema: "processing",
                table: "ai_provider_settings");

            migrationBuilder.DropColumn(
                name: "data_policy",
                schema: "processing",
                table: "ai_usage_calls");

            migrationBuilder.DropColumn(
                name: "data_mode",
                schema: "processing",
                table: "ai_provider_settings");
        }
    }
}

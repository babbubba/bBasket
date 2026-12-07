using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AiReasoningTelemetry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "max_output_tokens_requested",
                schema: "processing",
                table: "ai_usage_calls",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "reasoning_requested",
                schema: "processing",
                table: "ai_usage_calls",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "visible_output_measured",
                schema: "processing",
                table: "ai_usage_calls",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "visible_output_tokens",
                schema: "processing",
                table: "ai_usage_calls",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_ai_usage_calls_generation_budget",
                schema: "processing",
                table: "ai_usage_calls",
                sql: "max_output_tokens_requested IS NULL OR max_output_tokens_requested > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_ai_usage_calls_visible_tokens",
                schema: "processing",
                table: "ai_usage_calls",
                sql: "(visible_output_tokens IS NULL) = (visible_output_measured IS NULL) AND (visible_output_tokens IS NULL OR visible_output_tokens >= 0)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_ai_usage_calls_generation_budget",
                schema: "processing",
                table: "ai_usage_calls");

            migrationBuilder.DropCheckConstraint(
                name: "ck_ai_usage_calls_visible_tokens",
                schema: "processing",
                table: "ai_usage_calls");

            migrationBuilder.DropColumn(
                name: "max_output_tokens_requested",
                schema: "processing",
                table: "ai_usage_calls");

            migrationBuilder.DropColumn(
                name: "reasoning_requested",
                schema: "processing",
                table: "ai_usage_calls");

            migrationBuilder.DropColumn(
                name: "visible_output_measured",
                schema: "processing",
                table: "ai_usage_calls");

            migrationBuilder.DropColumn(
                name: "visible_output_tokens",
                schema: "processing",
                table: "ai_usage_calls");
        }
    }
}

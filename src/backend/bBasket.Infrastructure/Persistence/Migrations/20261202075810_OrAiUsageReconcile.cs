using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OrAiUsageReconcile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reconcile_checked_at",
                schema: "processing",
                table: "ai_usage_calls",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "reconciled_cost_usd",
                schema: "processing",
                table: "ai_usage_calls",
                type: "numeric(28,12)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "reconcile_checked_at",
                schema: "processing",
                table: "ai_usage_calls");

            migrationBuilder.DropColumn(
                name: "reconciled_cost_usd",
                schema: "processing",
                table: "ai_usage_calls");
        }
    }
}

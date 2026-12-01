using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class X1ExtractionAnomalies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_processing_jobs_counters",
                schema: "processing",
                table: "jobs");

            migrationBuilder.AddCheckConstraint(
                name: "ck_processing_jobs_counters",
                schema: "processing",
                table: "jobs",
                sql: "attempt BETWEEN 1 AND 3 AND draft_version > 0 AND dispatch_generation > 0 AND execution_generation >= 0 AND calls_used BETWEEN 0 AND call_budget AND call_budget BETWEEN 1 AND 64");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_processing_jobs_counters",
                schema: "processing",
                table: "jobs");

            migrationBuilder.AddCheckConstraint(
                name: "ck_processing_jobs_counters",
                schema: "processing",
                table: "jobs",
                sql: "attempt BETWEEN 1 AND 3 AND draft_version > 0 AND dispatch_generation > 0 AND execution_generation >= 0 AND calls_used BETWEEN 0 AND call_budget AND call_budget BETWEEN 1 AND 8");
        }
    }
}

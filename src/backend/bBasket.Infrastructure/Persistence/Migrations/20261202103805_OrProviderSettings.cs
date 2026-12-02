using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OrProviderSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_provider_settings",
                schema: "processing",
                columns: table => new
                {
                    provider = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    overridden = table.Column<bool>(type: "boolean", nullable: false),
                    base_url = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    api_key_mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    api_key_protected = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_provider_settings", x => x.provider);
                    table.CheckConstraint("ck_ai_provider_settings_key", "(api_key_mode = 'database') = (api_key_protected IS NOT NULL)");
                    table.CheckConstraint("ck_ai_provider_settings_key_mode", "api_key_mode IN ('deployment', 'database', 'none')");
                    table.CheckConstraint("ck_ai_provider_settings_override", "overridden = (base_url IS NOT NULL)");
                    table.CheckConstraint("ck_ai_provider_settings_provider", "provider IN ('OpenRouter', 'Sparky')");
                    table.CheckConstraint("ck_ai_provider_settings_version", "version > 0");
                    table.ForeignKey(
                        name: "FK_ai_provider_settings_asp_net_users_updated_by",
                        column: x => x.updated_by,
                        principalSchema: "personal",
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ai_provider_settings_updated_by",
                schema: "processing",
                table: "ai_provider_settings",
                column: "updated_by");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_provider_settings",
                schema: "processing");
        }
    }
}

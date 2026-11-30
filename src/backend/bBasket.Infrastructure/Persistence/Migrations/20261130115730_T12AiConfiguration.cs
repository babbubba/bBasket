using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace bBasket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T12AiConfiguration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_configuration_revisions",
                schema: "processing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    profiles_json = table.Column<string>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_configuration_revisions", x => x.id);
                    table.CheckConstraint("ck_ai_config_version", "version > 0");
                    table.ForeignKey(
                        name: "FK_ai_configuration_revisions_asp_net_users_actor_id",
                        column: x => x.actor_id,
                        principalSchema: "personal",
                        principalTable: "asp_net_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ai_configuration_revisions_actor_id",
                schema: "processing",
                table: "ai_configuration_revisions",
                column: "actor_id");

            migrationBuilder.CreateIndex(
                name: "IX_ai_configuration_revisions_version",
                schema: "processing",
                table: "ai_configuration_revisions",
                column: "version",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_configuration_revisions",
                schema: "processing");
        }
    }
}

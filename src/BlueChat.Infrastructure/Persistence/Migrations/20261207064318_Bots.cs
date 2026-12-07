using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Bots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "bot_id",
                schema: "org",
                table: "users_cache",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "bot_activities",
                schema: "chat",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    bot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    done = table.Column<bool>(type: "boolean", nullable: false),
                    error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bot_activities", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bot_installations",
                schema: "chat",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    bot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    team_id = table.Column<Guid>(type: "uuid", nullable: true),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    installed_by = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bot_installations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bots",
                schema: "admin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    blue_id_client_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    endpoint = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    sealed_key = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bots", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bot_activities_created_at",
                schema: "chat",
                table: "bot_activities",
                column: "created_at",
                filter: "done = false");

            migrationBuilder.CreateIndex(
                name: "ix_bot_activities_tenant_id",
                schema: "chat",
                table: "bot_activities",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_bot_installations_tenant_id",
                schema: "chat",
                table: "bot_installations",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_bot_installations_tenant_id_bot_id_team_id",
                schema: "chat",
                table: "bot_installations",
                columns: new[] { "tenant_id", "bot_id", "team_id" },
                unique: true,
                filter: "deleted_at IS NULL AND team_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_bot_installations_tenant_id_bot_id_user_id",
                schema: "chat",
                table: "bot_installations",
                columns: new[] { "tenant_id", "bot_id", "user_id" },
                unique: true,
                filter: "deleted_at IS NULL AND user_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_bots_tenant_id",
                schema: "admin",
                table: "bots",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_bots_tenant_id_blue_id_client_id",
                schema: "admin",
                table: "bots",
                columns: new[] { "tenant_id", "blue_id_client_id" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_bots_tenant_id_name",
                schema: "admin",
                table: "bots",
                columns: new[] { "tenant_id", "name" },
                unique: true,
                filter: "deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bot_activities",
                schema: "chat");

            migrationBuilder.DropTable(
                name: "bot_installations",
                schema: "chat");

            migrationBuilder.DropTable(
                name: "bots",
                schema: "admin");

            migrationBuilder.DropColumn(
                name: "bot_id",
                schema: "org",
                table: "users_cache");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChannelPreferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "sort_order",
                schema: "team",
                table: "team_members",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "channel_preferences",
                schema: "team",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    team_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hidden = table.Column<bool>(type: "boolean", nullable: false),
                    pinned_order = table.Column<int>(type: "integer", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_preferences", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_channel_preferences_tenant_id",
                schema: "team",
                table: "channel_preferences",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_channel_preferences_tenant_id_user_id",
                schema: "team",
                table: "channel_preferences",
                columns: new[] { "tenant_id", "user_id" });

            migrationBuilder.CreateIndex(
                name: "ix_channel_preferences_user_id_channel_id",
                schema: "team",
                table: "channel_preferences",
                columns: new[] { "user_id", "channel_id" },
                unique: true,
                filter: "deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_preferences",
                schema: "team");

            migrationBuilder.DropColumn(
                name: "sort_order",
                schema: "team",
                table: "team_members");
        }
    }
}

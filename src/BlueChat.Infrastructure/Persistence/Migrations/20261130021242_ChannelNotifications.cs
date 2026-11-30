using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChannelNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "include_thread_replies",
                schema: "team",
                table: "channel_preferences",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "notify_banner",
                schema: "team",
                table: "channel_preferences",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "notify_new_posts",
                schema: "team",
                table: "channel_preferences",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "post_follows",
                schema: "team",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    post_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    following = table.Column<bool>(type: "boolean", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_post_follows", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_post_follows_tenant_id",
                schema: "team",
                table: "post_follows",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_post_follows_tenant_id_post_id_user_id",
                schema: "team",
                table: "post_follows",
                columns: new[] { "tenant_id", "post_id", "user_id" },
                unique: true,
                filter: "deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "post_follows",
                schema: "team");

            migrationBuilder.DropColumn(
                name: "include_thread_replies",
                schema: "team",
                table: "channel_preferences");

            migrationBuilder.DropColumn(
                name: "notify_banner",
                schema: "team",
                table: "channel_preferences");

            migrationBuilder.DropColumn(
                name: "notify_new_posts",
                schema: "team",
                table: "channel_preferences");
        }
    }
}

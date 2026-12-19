using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChannelPinnedPosts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "channel_pinned_posts",
                schema: "team",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    team_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel_id = table.Column<Guid>(type: "uuid", nullable: false),
                    post_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pinned_by = table.Column<Guid>(type: "uuid", nullable: false),
                    pinned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_pinned_posts", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_channel_pinned_posts_tenant_id",
                schema: "team",
                table: "channel_pinned_posts",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_channel_pinned_posts_tenant_id_channel_id_pinned_at",
                schema: "team",
                table: "channel_pinned_posts",
                columns: new[] { "tenant_id", "channel_id", "pinned_at" });

            migrationBuilder.CreateIndex(
                name: "ix_channel_pinned_posts_tenant_id_channel_id_post_id",
                schema: "team",
                table: "channel_pinned_posts",
                columns: new[] { "tenant_id", "channel_id", "post_id" },
                unique: true,
                filter: "deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_pinned_posts",
                schema: "team");
        }
    }
}

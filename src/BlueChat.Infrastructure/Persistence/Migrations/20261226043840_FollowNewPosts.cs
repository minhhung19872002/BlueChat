using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FollowNewPosts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "follow_new_posts_since",
                schema: "team",
                table: "channel_preferences",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "post_read_marks",
                schema: "team",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    post_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    read_sequence = table.Column<long>(type: "bigint", nullable: false),
                    marked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_post_read_marks", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_channel_preferences_tenant_id_channel_id",
                schema: "team",
                table: "channel_preferences",
                columns: new[] { "tenant_id", "channel_id" },
                filter: "follow_new_posts_since IS NOT NULL AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_post_read_marks_tenant_id",
                schema: "team",
                table: "post_read_marks",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_post_read_marks_tenant_id_post_id_user_id",
                schema: "team",
                table: "post_read_marks",
                columns: new[] { "tenant_id", "post_id", "user_id" },
                unique: true,
                filter: "deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "post_read_marks",
                schema: "team");

            migrationBuilder.DropIndex(
                name: "ix_channel_preferences_tenant_id_channel_id",
                schema: "team",
                table: "channel_preferences");

            migrationBuilder.DropColumn(
                name: "follow_new_posts_since",
                schema: "team",
                table: "channel_preferences");
        }
    }
}

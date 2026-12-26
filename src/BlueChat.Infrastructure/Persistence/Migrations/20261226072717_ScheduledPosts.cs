using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ScheduledPosts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "channel_id",
                schema: "chat",
                table: "scheduled_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "team_id",
                schema: "chat",
                table: "scheduled_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_scheduled_messages_tenant_id_sender_id_status",
                schema: "chat",
                table: "scheduled_messages",
                columns: new[] { "tenant_id", "sender_id", "status" },
                filter: "channel_id IS NOT NULL AND deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_scheduled_messages_tenant_id_sender_id_status",
                schema: "chat",
                table: "scheduled_messages");

            migrationBuilder.DropColumn(
                name: "channel_id",
                schema: "chat",
                table: "scheduled_messages");

            migrationBuilder.DropColumn(
                name: "team_id",
                schema: "chat",
                table: "scheduled_messages");
        }
    }
}

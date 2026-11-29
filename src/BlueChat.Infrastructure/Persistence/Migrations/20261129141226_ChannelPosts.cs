using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChannelPosts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "channel_id",
                schema: "chat",
                table: "conversations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "team_id",
                schema: "chat",
                table: "conversations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_conversations_tenant_id_channel_id_last_message_at",
                schema: "chat",
                table: "conversations",
                columns: new[] { "tenant_id", "channel_id", "last_message_at" },
                filter: "channel_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_conversations_tenant_id_channel_id_last_message_at",
                schema: "chat",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "channel_id",
                schema: "chat",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "team_id",
                schema: "chat",
                table: "conversations");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChatListState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "hidden",
                schema: "chat",
                table: "conversation_members",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "marked_unread",
                schema: "chat",
                table: "conversation_members",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "muted_until",
                schema: "chat",
                table: "conversation_members",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "pinned_order",
                schema: "chat",
                table: "conversation_members",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_conversation_members_tenant_id_user_id_pinned_order",
                schema: "chat",
                table: "conversation_members",
                columns: new[] { "tenant_id", "user_id", "pinned_order" },
                filter: "pinned_order IS NOT NULL AND deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_conversation_members_tenant_id_user_id_pinned_order",
                schema: "chat",
                table: "conversation_members");

            migrationBuilder.DropColumn(
                name: "hidden",
                schema: "chat",
                table: "conversation_members");

            migrationBuilder.DropColumn(
                name: "marked_unread",
                schema: "chat",
                table: "conversation_members");

            migrationBuilder.DropColumn(
                name: "muted_until",
                schema: "chat",
                table: "conversation_members");

            migrationBuilder.DropColumn(
                name: "pinned_order",
                schema: "chat",
                table: "conversation_members");
        }
    }
}

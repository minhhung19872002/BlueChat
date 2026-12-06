using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ConversationCrossPost : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "cross_post_id",
                schema: "chat",
                table: "conversations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_conversations_tenant_id_cross_post_id",
                schema: "chat",
                table: "conversations",
                columns: new[] { "tenant_id", "cross_post_id" },
                filter: "cross_post_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_conversations_tenant_id_cross_post_id",
                schema: "chat",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "cross_post_id",
                schema: "chat",
                table: "conversations");
        }
    }
}

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChatJoinLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "join_link_token",
                schema: "chat",
                table: "conversations",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_conversations_join_link_token",
                schema: "chat",
                table: "conversations",
                column: "join_link_token",
                unique: true,
                filter: "join_link_token IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_conversations_join_link_token",
                schema: "chat",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "join_link_token",
                schema: "chat",
                table: "conversations");
        }
    }
}

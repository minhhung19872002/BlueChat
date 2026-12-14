using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MeetingChatUntilCallEnds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "until_call_ends",
                schema: "chat",
                table: "conversation_members",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "until_call_ends",
                schema: "chat",
                table: "conversation_members");
        }
    }
}

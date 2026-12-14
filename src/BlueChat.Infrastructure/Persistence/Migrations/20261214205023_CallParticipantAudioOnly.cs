using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CallParticipantAudioOnly : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "audio_only",
                schema: "chat",
                table: "call_participants",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "audio_only",
                schema: "chat",
                table: "call_participants");
        }
    }
}

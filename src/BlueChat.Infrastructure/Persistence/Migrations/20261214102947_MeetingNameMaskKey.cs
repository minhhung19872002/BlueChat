using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MeetingNameMaskKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "name_mask_key",
                schema: "meeting",
                table: "meetings",
                type: "bytea",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_meetings_conversation_id_name_mask",
                schema: "meeting",
                table: "meetings",
                column: "conversation_id",
                filter: "name_mask_key IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_meetings_conversation_id_name_mask",
                schema: "meeting",
                table: "meetings");

            migrationBuilder.DropColumn(
                name: "name_mask_key",
                schema: "meeting",
                table: "meetings");
        }
    }
}

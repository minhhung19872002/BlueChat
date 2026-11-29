using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VisibleReadPosition : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "visible_read_sequence",
                schema: "chat",
                table: "conversation_members",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            // Reads recorded before this column existed were made under the old rule (receipts were shown).
            migrationBuilder.Sql("UPDATE chat.conversation_members SET visible_read_sequence = last_read_sequence;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "visible_read_sequence",
                schema: "chat",
                table: "conversation_members");
        }
    }
}

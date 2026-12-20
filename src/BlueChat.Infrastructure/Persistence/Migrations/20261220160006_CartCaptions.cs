using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CartCaptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "cart_token",
                schema: "meeting",
                table: "meetings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_meetings_cart_token",
                schema: "meeting",
                table: "meetings",
                column: "cart_token",
                unique: true,
                filter: "cart_token IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_meetings_cart_token",
                schema: "meeting",
                table: "meetings");

            migrationBuilder.DropColumn(
                name: "cart_token",
                schema: "meeting",
                table: "meetings");
        }
    }
}

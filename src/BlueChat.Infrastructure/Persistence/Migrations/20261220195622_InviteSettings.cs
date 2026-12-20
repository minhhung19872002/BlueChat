using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InviteSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "invite_footer",
                schema: "tenant",
                table: "tenants",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "invite_help_url",
                schema: "tenant",
                table: "tenants",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "invite_legal_url",
                schema: "tenant",
                table: "tenants",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "invite_logo_url",
                schema: "tenant",
                table: "tenants",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "invite_footer",
                schema: "tenant",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "invite_help_url",
                schema: "tenant",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "invite_legal_url",
                schema: "tenant",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "invite_logo_url",
                schema: "tenant",
                table: "tenants");
        }
    }
}

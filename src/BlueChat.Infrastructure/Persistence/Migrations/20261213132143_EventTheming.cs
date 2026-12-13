using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EventTheming : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "banner_file_id",
                schema: "meeting",
                table: "meetings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "logo_file_id",
                schema: "meeting",
                table: "meetings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "theme_color",
                schema: "meeting",
                table: "meetings",
                type: "character varying(7)",
                maxLength: 7,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "banner_file_id",
                schema: "meeting",
                table: "meetings");

            migrationBuilder.DropColumn(
                name: "logo_file_id",
                schema: "meeting",
                table: "meetings");

            migrationBuilder.DropColumn(
                name: "theme_color",
                schema: "meeting",
                table: "meetings");
        }
    }
}

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PresenceWorkHours : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "work_days",
                schema: "presence",
                table: "settings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "work_end_minute",
                schema: "presence",
                table: "settings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "work_start_minute",
                schema: "presence",
                table: "settings",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "work_days",
                schema: "presence",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "work_end_minute",
                schema: "presence",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "work_start_minute",
                schema: "presence",
                table: "settings");
        }
    }
}

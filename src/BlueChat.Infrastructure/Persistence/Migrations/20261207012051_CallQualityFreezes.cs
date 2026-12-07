using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CallQualityFreezes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "video_freeze_ms",
                schema: "chat",
                table: "call_quality_reports",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "video_freezes",
                schema: "chat",
                table: "call_quality_reports",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "video_freeze_ms",
                schema: "chat",
                table: "call_quality_reports");

            migrationBuilder.DropColumn(
                name: "video_freezes",
                schema: "chat",
                table: "call_quality_reports");
        }
    }
}

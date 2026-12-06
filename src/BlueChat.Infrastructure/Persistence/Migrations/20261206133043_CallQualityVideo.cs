using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CallQualityVideo : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "video_frame_loss_avg",
                schema: "chat",
                table: "call_quality_reports",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "video_loss_avg",
                schema: "chat",
                table: "call_quality_reports",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "video_packets",
                schema: "chat",
                table: "call_quality_reports",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "video_quality",
                schema: "chat",
                table: "call_quality_reports",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Unclassified"); // reports from before video was measured
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "video_frame_loss_avg",
                schema: "chat",
                table: "call_quality_reports");

            migrationBuilder.DropColumn(
                name: "video_loss_avg",
                schema: "chat",
                table: "call_quality_reports");

            migrationBuilder.DropColumn(
                name: "video_packets",
                schema: "chat",
                table: "call_quality_reports");

            migrationBuilder.DropColumn(
                name: "video_quality",
                schema: "chat",
                table: "call_quality_reports");
        }
    }
}

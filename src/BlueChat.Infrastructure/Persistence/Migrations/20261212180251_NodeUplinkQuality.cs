using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NodeUplinkQuality : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "node_jitter_up_ms_avg",
                schema: "chat",
                table: "call_quality_reports",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "node_loss_up_avg",
                schema: "chat",
                table: "call_quality_reports",
                type: "double precision",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "node_jitter_up_ms_avg",
                schema: "chat",
                table: "call_quality_reports");

            migrationBuilder.DropColumn(
                name: "node_loss_up_avg",
                schema: "chat",
                table: "call_quality_reports");
        }
    }
}

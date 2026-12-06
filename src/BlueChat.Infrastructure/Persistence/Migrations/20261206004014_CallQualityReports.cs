using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CallQualityReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "call_quality_reports",
                schema: "chat",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    call_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    to = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    audio_packets = table.Column<int>(type: "integer", nullable: false),
                    rtt_ms_avg = table.Column<double>(type: "double precision", nullable: true),
                    rtt_ms_max = table.Column<double>(type: "double precision", nullable: true),
                    loss_up_avg = table.Column<double>(type: "double precision", nullable: true),
                    loss_down_avg = table.Column<double>(type: "double precision", nullable: true),
                    jitter_ms_avg = table.Column<double>(type: "double precision", nullable: true),
                    connection = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    quality = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_call_quality_reports", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_call_quality_reports_tenant_id",
                schema: "chat",
                table: "call_quality_reports",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_call_quality_reports_tenant_id_call_id_user_id",
                schema: "chat",
                table: "call_quality_reports",
                columns: new[] { "tenant_id", "call_id", "user_id" });

            migrationBuilder.CreateIndex(
                name: "ix_call_quality_reports_tenant_id_from",
                schema: "chat",
                table: "call_quality_reports",
                columns: new[] { "tenant_id", "from" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "call_quality_reports",
                schema: "chat");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CallReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "message_id",
                schema: "chat",
                table: "message_reports",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "call_id",
                schema: "chat",
                table: "message_reports",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_message_reports_tenant_id_reporter_id_call_id",
                schema: "chat",
                table: "message_reports",
                columns: new[] { "tenant_id", "reporter_id", "call_id" },
                unique: true,
                filter: "deleted_at IS NULL AND call_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_message_reports_tenant_id_reporter_id_call_id",
                schema: "chat",
                table: "message_reports");

            migrationBuilder.DropColumn(
                name: "call_id",
                schema: "chat",
                table: "message_reports");

            migrationBuilder.AlterColumn<Guid>(
                name: "message_id",
                schema: "chat",
                table: "message_reports",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}

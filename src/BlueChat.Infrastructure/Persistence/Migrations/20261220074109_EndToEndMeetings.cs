using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EndToEndMeetings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "e2ee_epoch",
                schema: "chat",
                table: "calls",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "e2ee_leader",
                schema: "chat",
                table: "calls",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "e2ee_wrapped",
                schema: "chat",
                table: "call_participants",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "e2ee_epoch",
                schema: "chat",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "e2ee_leader",
                schema: "chat",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "e2ee_wrapped",
                schema: "chat",
                table: "call_participants");
        }
    }
}

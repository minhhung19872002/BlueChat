using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CallTimer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "timer_ends_at",
                schema: "chat",
                table: "calls",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "timer_remaining_seconds",
                schema: "chat",
                table: "calls",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "timer_seconds",
                schema: "chat",
                table: "calls",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "timer_ends_at",
                schema: "chat",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "timer_remaining_seconds",
                schema: "chat",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "timer_seconds",
                schema: "chat",
                table: "calls");
        }
    }
}

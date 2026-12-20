using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TransferCallContext : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "context_for",
                schema: "chat",
                table: "calls",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "context_from",
                schema: "chat",
                table: "calls",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "context_summary",
                schema: "chat",
                table: "calls",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "context_topic",
                schema: "chat",
                table: "calls",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "context_for",
                schema: "chat",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "context_from",
                schema: "chat",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "context_summary",
                schema: "chat",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "context_topic",
                schema: "chat",
                table: "calls");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TransferRingBack : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ring_back_to",
                schema: "chat",
                table: "calls",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "transferred_at",
                schema: "chat",
                table: "calls",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "transferred_to",
                schema: "chat",
                table: "calls",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ring_back_to",
                schema: "chat",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "transferred_at",
                schema: "chat",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "transferred_to",
                schema: "chat",
                table: "calls");
        }
    }
}

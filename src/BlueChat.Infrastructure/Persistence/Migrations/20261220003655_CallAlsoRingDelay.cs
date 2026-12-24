using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CallAlsoRingDelay : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "also_ring_at",
                schema: "chat",
                table: "calls",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "also_ring_for",
                schema: "chat",
                table: "calls",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<List<Guid>>(
                name: "also_ring_user_ids",
                schema: "chat",
                table: "calls",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'::uuid[]");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "also_ring_at",
                schema: "chat",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "also_ring_for",
                schema: "chat",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "also_ring_user_ids",
                schema: "chat",
                table: "calls");
        }
    }
}

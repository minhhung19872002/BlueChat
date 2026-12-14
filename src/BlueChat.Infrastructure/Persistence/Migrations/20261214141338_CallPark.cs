using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CallPark : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "park_code",
                schema: "chat",
                table: "calls",
                type: "character varying(6)",
                maxLength: 6,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "parked_at",
                schema: "chat",
                table: "calls",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "parked_by",
                schema: "chat",
                table: "calls",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_calls_tenant_id_park_code",
                schema: "chat",
                table: "calls",
                columns: new[] { "tenant_id", "park_code" },
                unique: true,
                filter: "park_code IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_calls_tenant_id_park_code",
                schema: "chat",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "park_code",
                schema: "chat",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "parked_at",
                schema: "chat",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "parked_by",
                schema: "chat",
                table: "calls");
        }
    }
}

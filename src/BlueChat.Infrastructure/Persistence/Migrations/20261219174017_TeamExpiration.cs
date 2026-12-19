using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TeamExpiration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "team_lifetime_days",
                schema: "tenant",
                table: "tenants",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "team_lifetime_since",
                schema: "tenant",
                table: "tenants",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "expiry_notice_days",
                schema: "team",
                table: "teams",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "renewed_at",
                schema: "team",
                table: "teams",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "team_lifetime_days",
                schema: "tenant",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "team_lifetime_since",
                schema: "tenant",
                table: "tenants");

            migrationBuilder.DropColumn(
                name: "expiry_notice_days",
                schema: "team",
                table: "teams");

            migrationBuilder.DropColumn(
                name: "renewed_at",
                schema: "team",
                table: "teams");
        }
    }
}

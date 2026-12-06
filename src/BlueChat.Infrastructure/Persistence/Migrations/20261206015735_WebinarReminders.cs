using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WebinarReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reminded_day_at",
                schema: "meeting",
                table: "webinar_registrations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reminded_hour_at",
                schema: "meeting",
                table: "webinar_registrations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "sealed_token",
                schema: "meeting",
                table: "webinar_registrations",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "reminded_day_at",
                schema: "meeting",
                table: "webinar_registrations");

            migrationBuilder.DropColumn(
                name: "reminded_hour_at",
                schema: "meeting",
                table: "webinar_registrations");

            migrationBuilder.DropColumn(
                name: "sealed_token",
                schema: "meeting",
                table: "webinar_registrations");
        }
    }
}

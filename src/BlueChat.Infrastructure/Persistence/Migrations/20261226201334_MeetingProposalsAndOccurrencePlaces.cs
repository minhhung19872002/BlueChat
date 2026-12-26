using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MeetingProposalsAndOccurrencePlaces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "location",
                schema: "meeting",
                table: "occurrences",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "proposed_end",
                schema: "meeting",
                table: "invitees",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "proposed_start",
                schema: "meeting",
                table: "invitees",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "location",
                schema: "meeting",
                table: "occurrences");

            migrationBuilder.DropColumn(
                name: "proposed_end",
                schema: "meeting",
                table: "invitees");

            migrationBuilder.DropColumn(
                name: "proposed_start",
                schema: "meeting",
                table: "invitees");
        }
    }
}

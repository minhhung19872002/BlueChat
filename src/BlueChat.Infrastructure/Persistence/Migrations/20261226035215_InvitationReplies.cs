using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InvitationReplies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "replied_at",
                schema: "meeting",
                table: "occurrence_responses",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "replied_at",
                schema: "meeting",
                table: "invitees",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "reply_token",
                schema: "meeting",
                table: "invitees",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "replied_at",
                schema: "meeting",
                table: "occurrence_responses");

            migrationBuilder.DropColumn(
                name: "replied_at",
                schema: "meeting",
                table: "invitees");

            migrationBuilder.DropColumn(
                name: "reply_token",
                schema: "meeting",
                table: "invitees");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TransferToVoicemail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "voicemail_at",
                schema: "chat",
                table: "calls",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "voicemail_for",
                schema: "chat",
                table: "calls",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "voicemail_from",
                schema: "chat",
                table: "calls",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "voicemail_at",
                schema: "chat",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "voicemail_for",
                schema: "chat",
                table: "calls");

            migrationBuilder.DropColumn(
                name: "voicemail_from",
                schema: "chat",
                table: "calls");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SubscriptionRecordings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "adhoc_calls",
                schema: "chat",
                table: "change_subscriptions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "meeting_id",
                schema: "chat",
                table: "change_subscriptions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "organiser_id",
                schema: "chat",
                table: "change_subscriptions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "recordings",
                schema: "chat",
                table: "change_subscriptions",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "adhoc_calls",
                schema: "chat",
                table: "change_subscriptions");

            migrationBuilder.DropColumn(
                name: "meeting_id",
                schema: "chat",
                table: "change_subscriptions");

            migrationBuilder.DropColumn(
                name: "organiser_id",
                schema: "chat",
                table: "change_subscriptions");

            migrationBuilder.DropColumn(
                name: "recordings",
                schema: "chat",
                table: "change_subscriptions");
        }
    }
}

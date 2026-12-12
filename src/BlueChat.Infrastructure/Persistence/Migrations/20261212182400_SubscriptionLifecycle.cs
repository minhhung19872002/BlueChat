using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SubscriptionLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "challenged_at",
                schema: "chat",
                table: "change_subscriptions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "lifecycle_notification_url",
                schema: "chat",
                table: "change_subscriptions",
                type: "character varying(2048)",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "lifecycle_event",
                schema: "chat",
                table: "change_notifications",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "challenged_at",
                schema: "chat",
                table: "change_subscriptions");

            migrationBuilder.DropColumn(
                name: "lifecycle_notification_url",
                schema: "chat",
                table: "change_subscriptions");

            migrationBuilder.DropColumn(
                name: "lifecycle_event",
                schema: "chat",
                table: "change_notifications");
        }
    }
}

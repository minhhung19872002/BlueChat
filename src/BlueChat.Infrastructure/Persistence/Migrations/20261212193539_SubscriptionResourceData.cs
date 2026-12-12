using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SubscriptionResourceData : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "encryption_certificate",
                schema: "chat",
                table: "change_subscriptions",
                type: "character varying(8192)",
                maxLength: 8192,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "encryption_certificate_id",
                schema: "chat",
                table: "change_subscriptions",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "include_resource_data",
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
                name: "encryption_certificate",
                schema: "chat",
                table: "change_subscriptions");

            migrationBuilder.DropColumn(
                name: "encryption_certificate_id",
                schema: "chat",
                table: "change_subscriptions");

            migrationBuilder.DropColumn(
                name: "include_resource_data",
                schema: "chat",
                table: "change_subscriptions");
        }
    }
}

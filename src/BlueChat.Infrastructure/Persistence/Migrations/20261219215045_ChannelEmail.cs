using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChannelEmail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "teams");

            migrationBuilder.AddColumn<bool>(
                name: "channel_email_off",
                schema: "tenant",
                table: "tenants",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "channel_emails",
                schema: "teams",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    team_id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    local_part = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    senders = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    domains = table.Column<List<string>>(type: "text[]", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_emails", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_channel_emails_local_part",
                schema: "teams",
                table: "channel_emails",
                column: "local_part",
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_channel_emails_tenant_id",
                schema: "teams",
                table: "channel_emails",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_channel_emails_tenant_id_channel_id",
                schema: "teams",
                table: "channel_emails",
                columns: new[] { "tenant_id", "channel_id" },
                unique: true,
                filter: "deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_emails",
                schema: "teams");

            migrationBuilder.DropColumn(
                name: "channel_email_off",
                schema: "tenant",
                table: "tenants");
        }
    }
}

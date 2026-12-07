using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChannelExternalShares : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "external_share_id",
                schema: "team",
                table: "channel_members",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "channel_external_shares",
                schema: "team",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    channel_id = table.Column<Guid>(type: "uuid", nullable: false),
                    team_id = table.Column<Guid>(type: "uuid", nullable: false),
                    partner_tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    owner_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    partner_team_id = table.Column<Guid>(type: "uuid", nullable: true),
                    partner_team_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    status = table.Column<int>(type: "integer", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    invited_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_channel_external_shares", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_channel_external_shares_channel_id_partner_tenant_id_owner_",
                schema: "team",
                table: "channel_external_shares",
                columns: new[] { "channel_id", "partner_tenant_id", "owner_subject" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_channel_external_shares_partner_tenant_id_partner_team_id",
                schema: "team",
                table: "channel_external_shares",
                columns: new[] { "partner_tenant_id", "partner_team_id" });

            migrationBuilder.CreateIndex(
                name: "ix_channel_external_shares_tenant_id",
                schema: "team",
                table: "channel_external_shares",
                column: "tenant_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "channel_external_shares",
                schema: "team");

            migrationBuilder.DropColumn(
                name: "external_share_id",
                schema: "team",
                table: "channel_members");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NetworkSites : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "building",
                schema: "chat",
                table: "call_quality_reports",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "network_sites",
                schema: "admin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    network_ip = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: false),
                    network_range = table.Column<int>(type: "integer", nullable: false),
                    network_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    building_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    city = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    country = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    inside_corp = table.Column<bool>(type: "boolean", nullable: false),
                    public_ip = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_network_sites", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_network_sites_tenant_id",
                schema: "admin",
                table: "network_sites",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_network_sites_tenant_id_network_ip_network_range",
                schema: "admin",
                table: "network_sites",
                columns: new[] { "tenant_id", "network_ip", "network_range" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "network_sites",
                schema: "admin");

            migrationBuilder.DropColumn(
                name: "building",
                schema: "chat",
                table: "call_quality_reports");
        }
    }
}

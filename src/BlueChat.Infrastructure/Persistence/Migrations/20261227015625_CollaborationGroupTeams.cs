using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CollaborationGroupTeams : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "blue_id_group_id",
                schema: "team",
                table: "teams",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<List<Guid>>(
                name: "owner_ids",
                schema: "org",
                table: "directory_groups",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "owners_read_at",
                schema: "org",
                table: "directory_groups",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "type",
                schema: "org",
                table: "directory_groups",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "visibility",
                schema: "org",
                table: "directory_groups",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_teams_tenant_id_blue_id_group_id",
                schema: "team",
                table: "teams",
                columns: new[] { "tenant_id", "blue_id_group_id" },
                unique: true,
                filter: "blue_id_group_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_teams_tenant_id_blue_id_group_id",
                schema: "team",
                table: "teams");

            migrationBuilder.DropColumn(
                name: "blue_id_group_id",
                schema: "team",
                table: "teams");

            migrationBuilder.DropColumn(
                name: "owner_ids",
                schema: "org",
                table: "directory_groups");

            migrationBuilder.DropColumn(
                name: "owners_read_at",
                schema: "org",
                table: "directory_groups");

            migrationBuilder.DropColumn(
                name: "type",
                schema: "org",
                table: "directory_groups");

            migrationBuilder.DropColumn(
                name: "visibility",
                schema: "org",
                table: "directory_groups");
        }
    }
}

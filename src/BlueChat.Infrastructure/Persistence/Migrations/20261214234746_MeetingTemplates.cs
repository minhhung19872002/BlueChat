using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MeetingTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "pk_templates",
                schema: "team",
                table: "templates");

            migrationBuilder.RenameIndex(
                name: "ix_templates_tenant_id",
                schema: "team",
                table: "templates",
                newName: "ix_templates_tenant_id1");

            migrationBuilder.AddPrimaryKey(
                name: "pk_templates1",
                schema: "team",
                table: "templates",
                column: "id");

            migrationBuilder.CreateTable(
                name: "templates",
                schema: "meeting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    description = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    values = table.Column<string>(type: "jsonb", nullable: false),
                    locked = table.Column<List<string>>(type: "text[]", nullable: false),
                    hidden = table.Column<List<string>>(type: "text[]", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_templates", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_templates_tenant_id",
                schema: "meeting",
                table: "templates",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_templates_tenant_id_name",
                schema: "meeting",
                table: "templates",
                columns: new[] { "tenant_id", "name" },
                unique: true,
                filter: "deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "templates",
                schema: "meeting");

            migrationBuilder.DropPrimaryKey(
                name: "pk_templates1",
                schema: "team",
                table: "templates");

            migrationBuilder.RenameIndex(
                name: "ix_templates_tenant_id1",
                schema: "team",
                table: "templates",
                newName: "ix_templates_tenant_id");

            migrationBuilder.AddPrimaryKey(
                name: "pk_templates",
                schema: "team",
                table: "templates",
                column: "id");
        }
    }
}

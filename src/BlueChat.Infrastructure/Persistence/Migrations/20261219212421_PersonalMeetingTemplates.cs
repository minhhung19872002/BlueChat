using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PersonalMeetingTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_templates_tenant_id_name",
                schema: "meeting",
                table: "templates");

            migrationBuilder.AddColumn<Guid>(
                name: "owner_id",
                schema: "meeting",
                table: "templates",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_templates_tenant_id_name",
                schema: "meeting",
                table: "templates",
                columns: new[] { "tenant_id", "name" },
                unique: true,
                filter: "deleted_at IS NULL AND owner_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_templates_tenant_id_owner_id_name",
                schema: "meeting",
                table: "templates",
                columns: new[] { "tenant_id", "owner_id", "name" },
                unique: true,
                filter: "deleted_at IS NULL AND owner_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_templates_tenant_id_name",
                schema: "meeting",
                table: "templates");

            migrationBuilder.DropIndex(
                name: "ix_templates_tenant_id_owner_id_name",
                schema: "meeting",
                table: "templates");

            migrationBuilder.DropColumn(
                name: "owner_id",
                schema: "meeting",
                table: "templates");

            migrationBuilder.CreateIndex(
                name: "ix_templates_tenant_id_name",
                schema: "meeting",
                table: "templates",
                columns: new[] { "tenant_id", "name" },
                unique: true,
                filter: "deleted_at IS NULL");
        }
    }
}

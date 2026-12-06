using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FileVersions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "version",
                schema: "files",
                table: "files",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "version_at",
                schema: "files",
                table: "files",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "version_by",
                schema: "files",
                table: "files",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "version_of",
                schema: "files",
                table: "files",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_files_tenant_id_version_of",
                schema: "files",
                table: "files",
                columns: new[] { "tenant_id", "version_of" },
                filter: "version_of IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_files_tenant_id_version_of",
                schema: "files",
                table: "files");

            migrationBuilder.DropColumn(
                name: "version",
                schema: "files",
                table: "files");

            migrationBuilder.DropColumn(
                name: "version_at",
                schema: "files",
                table: "files");

            migrationBuilder.DropColumn(
                name: "version_by",
                schema: "files",
                table: "files");

            migrationBuilder.DropColumn(
                name: "version_of",
                schema: "files",
                table: "files");
        }
    }
}

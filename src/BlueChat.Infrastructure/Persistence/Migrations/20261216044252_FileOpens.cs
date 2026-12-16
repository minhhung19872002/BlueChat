using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FileOpens : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "file_opens",
                schema: "files",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_id = table.Column<Guid>(type: "uuid", nullable: false),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_file_opens", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_file_opens_tenant_id",
                schema: "files",
                table: "file_opens",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_file_opens_tenant_id_user_id_file_id",
                schema: "files",
                table: "file_opens",
                columns: new[] { "tenant_id", "user_id", "file_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_file_opens_tenant_id_user_id_opened_at",
                schema: "files",
                table: "file_opens",
                columns: new[] { "tenant_id", "user_id", "opened_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "file_opens",
                schema: "files");
        }
    }
}

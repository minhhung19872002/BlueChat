using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PolicyGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "directory_group_members",
                schema: "org",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    group_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_directory_group_members", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "directory_groups",
                schema: "org",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    blue_id_group_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    display_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    mail = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_directory_groups", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "policy_group_assignments",
                schema: "admin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    group_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    rank = table.Column<int>(type: "integer", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_policy_group_assignments", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_directory_group_members_tenant_id",
                schema: "org",
                table: "directory_group_members",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_directory_group_members_tenant_id_group_id_user_id",
                schema: "org",
                table: "directory_group_members",
                columns: new[] { "tenant_id", "group_id", "user_id" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_directory_group_members_tenant_id_user_id",
                schema: "org",
                table: "directory_group_members",
                columns: new[] { "tenant_id", "user_id" });

            migrationBuilder.CreateIndex(
                name: "ix_directory_groups_tenant_id",
                schema: "org",
                table: "directory_groups",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_directory_groups_tenant_id_blue_id_group_id",
                schema: "org",
                table: "directory_groups",
                columns: new[] { "tenant_id", "blue_id_group_id" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_policy_group_assignments_policy_id",
                schema: "admin",
                table: "policy_group_assignments",
                column: "policy_id");

            migrationBuilder.CreateIndex(
                name: "ix_policy_group_assignments_tenant_id",
                schema: "admin",
                table: "policy_group_assignments",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_policy_group_assignments_tenant_id_group_id_type",
                schema: "admin",
                table: "policy_group_assignments",
                columns: new[] { "tenant_id", "group_id", "type" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_policy_group_assignments_tenant_id_type_rank",
                schema: "admin",
                table: "policy_group_assignments",
                columns: new[] { "tenant_id", "type", "rank" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "directory_group_members",
                schema: "org");

            migrationBuilder.DropTable(
                name: "directory_groups",
                schema: "org");

            migrationBuilder.DropTable(
                name: "policy_group_assignments",
                schema: "admin");
        }
    }
}

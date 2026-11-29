using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChatMembership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "event_data",
                schema: "chat",
                table: "messages",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "history_to_sequence",
                schema: "chat",
                table: "conversation_members",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "policies",
                schema: "admin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    is_default = table.Column<bool>(type: "boolean", nullable: false),
                    settings = table.Column<string>(type: "jsonb", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_policies", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "policy_assignments",
                schema: "admin",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_policy_assignments", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_policies_tenant_id",
                schema: "admin",
                table: "policies",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_policies_tenant_id_type_default",
                schema: "admin",
                table: "policies",
                columns: new[] { "tenant_id", "type" },
                unique: true,
                filter: "is_default AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_policies_tenant_id_type_name",
                schema: "admin",
                table: "policies",
                columns: new[] { "tenant_id", "type", "name" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_policy_assignments_policy_id",
                schema: "admin",
                table: "policy_assignments",
                column: "policy_id");

            migrationBuilder.CreateIndex(
                name: "ix_policy_assignments_tenant_id",
                schema: "admin",
                table: "policy_assignments",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_policy_assignments_tenant_id_user_id_type",
                schema: "admin",
                table: "policy_assignments",
                columns: new[] { "tenant_id", "user_id", "type" },
                unique: true,
                filter: "deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "policies",
                schema: "admin");

            migrationBuilder.DropTable(
                name: "policy_assignments",
                schema: "admin");

            migrationBuilder.DropColumn(
                name: "event_data",
                schema: "chat",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "history_to_sequence",
                schema: "chat",
                table: "conversation_members");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExternalChats : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "external_tenant_id",
                schema: "org",
                table: "users_cache",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "federation_id",
                schema: "chat",
                table: "conversations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "federation_outbox",
                schema: "chat",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    federation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    client_message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    done = table.Column<bool>(type: "boolean", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_federation_outbox", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_conversations_tenant_id_federation_id",
                schema: "chat",
                table: "conversations",
                columns: new[] { "tenant_id", "federation_id" },
                unique: true,
                filter: "federation_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_federation_outbox_due_at",
                schema: "chat",
                table: "federation_outbox",
                column: "due_at",
                filter: "done = false");

            migrationBuilder.CreateIndex(
                name: "ix_federation_outbox_tenant_id",
                schema: "chat",
                table: "federation_outbox",
                column: "tenant_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "federation_outbox",
                schema: "chat");

            migrationBuilder.DropIndex(
                name: "ix_conversations_tenant_id_federation_id",
                schema: "chat",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "external_tenant_id",
                schema: "org",
                table: "users_cache");

            migrationBuilder.DropColumn(
                name: "federation_id",
                schema: "chat",
                table: "conversations");
        }
    }
}

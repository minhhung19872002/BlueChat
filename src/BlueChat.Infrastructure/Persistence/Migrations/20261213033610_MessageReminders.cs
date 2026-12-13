using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MessageReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "message_reminders",
                schema: "chat",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    notified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_message_reminders", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_message_reminders_due_at",
                schema: "chat",
                table: "message_reminders",
                column: "due_at",
                filter: "deleted_at IS NULL AND notified_at IS NULL AND completed_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_message_reminders_tenant_id",
                schema: "chat",
                table: "message_reminders",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_message_reminders_tenant_id_user_id_message_id",
                schema: "chat",
                table: "message_reminders",
                columns: new[] { "tenant_id", "user_id", "message_id" },
                unique: true,
                filter: "deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "message_reminders",
                schema: "chat");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MessageChanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "change_sequence",
                schema: "chat",
                table: "messages",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "next_change_sequence",
                schema: "chat",
                table: "conversations",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.CreateTable(
                name: "message_versions",
                schema: "chat",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    body_html = table.Column<string>(type: "text", nullable: false),
                    body_text = table.Column<string>(type: "text", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_message_versions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "reactions",
                schema: "chat",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    emoji = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reactions", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_messages_tenant_id_conversation_id_change_sequence",
                schema: "chat",
                table: "messages",
                columns: new[] { "tenant_id", "conversation_id", "change_sequence" });

            migrationBuilder.CreateIndex(
                name: "ix_message_versions_tenant_id",
                schema: "chat",
                table: "message_versions",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_message_versions_tenant_id_message_id_version",
                schema: "chat",
                table: "message_versions",
                columns: new[] { "tenant_id", "message_id", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_reactions_tenant_id",
                schema: "chat",
                table: "reactions",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_reactions_tenant_id_conversation_id_message_id",
                schema: "chat",
                table: "reactions",
                columns: new[] { "tenant_id", "conversation_id", "message_id" });

            migrationBuilder.CreateIndex(
                name: "ix_reactions_tenant_id_message_id_user_id_emoji",
                schema: "chat",
                table: "reactions",
                columns: new[] { "tenant_id", "message_id", "user_id", "emoji" },
                unique: true,
                filter: "deleted_at IS NULL");

            // Existing rows: a message's first change is its creation, so the change numbers continue the sequences.
            migrationBuilder.Sql("UPDATE chat.messages SET change_sequence = sequence;");
            migrationBuilder.Sql("UPDATE chat.conversations SET next_change_sequence = next_sequence;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "message_versions",
                schema: "chat");

            migrationBuilder.DropTable(
                name: "reactions",
                schema: "chat");

            migrationBuilder.DropIndex(
                name: "ix_messages_tenant_id_conversation_id_change_sequence",
                schema: "chat",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "change_sequence",
                schema: "chat",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "next_change_sequence",
                schema: "chat",
                table: "conversations");
        }
    }
}

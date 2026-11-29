using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChatCore : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "chat");

            migrationBuilder.CreateTable(
                name: "conversation_members",
                schema: "chat",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    joined_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    history_from_sequence = table.Column<long>(type: "bigint", nullable: false),
                    last_read_sequence = table.Column<long>(type: "bigint", nullable: false),
                    last_delivered_sequence = table.Column<long>(type: "bigint", nullable: false),
                    left_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_conversation_members", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "conversations",
                schema: "chat",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    avatar_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    direct_user_one_id = table.Column<Guid>(type: "uuid", nullable: true),
                    direct_user_two_id = table.Column<Guid>(type: "uuid", nullable: true),
                    self_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    next_sequence = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    last_message_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_conversations", x => x.id);
                    table.CheckConstraint("ck_conversations_direct_members", "(type <> 'OneOnOne') OR (direct_user_one_id IS NOT NULL AND direct_user_two_id IS NOT NULL AND direct_user_one_id < direct_user_two_id)");
                    table.CheckConstraint("ck_conversations_self_member", "(type <> 'Self') OR self_user_id IS NOT NULL");
                });

            CreatePartitionedMessages(migrationBuilder);

            migrationBuilder.CreateIndex(
                name: "ix_conversation_members_conversation_id_user_id",
                schema: "chat",
                table: "conversation_members",
                columns: new[] { "conversation_id", "user_id" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_conversation_members_tenant_id",
                schema: "chat",
                table: "conversation_members",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_conversation_members_tenant_id_user_id_left_at",
                schema: "chat",
                table: "conversation_members",
                columns: new[] { "tenant_id", "user_id", "left_at" });

            migrationBuilder.CreateIndex(
                name: "ix_conversations_tenant_id",
                schema: "chat",
                table: "conversations",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_conversations_tenant_id_direct_user_one_id_direct_user_two_",
                schema: "chat",
                table: "conversations",
                columns: new[] { "tenant_id", "direct_user_one_id", "direct_user_two_id" },
                unique: true,
                filter: "type = 'OneOnOne' AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_conversations_tenant_id_last_message_at",
                schema: "chat",
                table: "conversations",
                columns: new[] { "tenant_id", "last_message_at" });

            migrationBuilder.CreateIndex(
                name: "ix_conversations_tenant_id_self_user_id",
                schema: "chat",
                table: "conversations",
                columns: new[] { "tenant_id", "self_user_id" },
                unique: true,
                filter: "type = 'Self' AND deleted_at IS NULL");

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "conversation_members",
                schema: "chat");

            migrationBuilder.DropTable(
                name: "conversations",
                schema: "chat");

            migrationBuilder.DropTable(
                name: "messages",
                schema: "chat");
        }

        private static void CreatePartitionedMessages(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TABLE chat.messages (
                    id uuid NOT NULL,
                    conversation_id uuid NOT NULL,
                    sequence bigint NOT NULL,
                    sender_id uuid NOT NULL,
                    client_message_id uuid NOT NULL,
                    kind character varying(20) NOT NULL,
                    body_html text NOT NULL,
                    body_text text NOT NULL,
                    importance character varying(20) NOT NULL,
                    edited_at timestamp with time zone NULL,
                    tenant_id uuid NOT NULL,
                    created_at timestamp with time zone NOT NULL,
                    created_by uuid NULL,
                    updated_at timestamp with time zone NOT NULL,
                    updated_by uuid NULL,
                    deleted_at timestamp with time zone NULL,
                    CONSTRAINT pk_messages PRIMARY KEY (tenant_id, id),
                    CONSTRAINT uq_messages_sequence UNIQUE (tenant_id, conversation_id, sequence),
                    CONSTRAINT uq_messages_client_id UNIQUE (tenant_id, sender_id, client_message_id)
                ) PARTITION BY HASH (tenant_id);
                """);
            for (var partition = 0; partition < 32; partition++)
            {
                migrationBuilder.Sql($"CREATE TABLE chat.messages_p{partition} PARTITION OF chat.messages FOR VALUES WITH (MODULUS 32, REMAINDER {partition});");
            }

            migrationBuilder.Sql("CREATE INDEX ix_messages_tenant_id ON chat.messages (tenant_id);");
        }
    }
}

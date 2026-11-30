using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Meetings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "meeting");

            migrationBuilder.CreateTable(
                name: "invitees",
                schema: "meeting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    meeting_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    required = table.Column<bool>(type: "boolean", nullable: false),
                    response = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invitees", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "meetings",
                schema: "meeting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organizer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    description_html = table.Column<string>(type: "character varying(32000)", maxLength: 32000, nullable: true),
                    start_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    end_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    time_zone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    recurrence = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    channel_id = table.Column<Guid>(type: "uuid", nullable: true),
                    join_code = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    passcode_hash = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ics_uid = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ics_sequence = table.Column<int>(type: "integer", nullable: false),
                    options = table.Column<string>(type: "jsonb", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_meetings", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_invitees_tenant_id",
                schema: "meeting",
                table: "invitees",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_invitees_tenant_id_meeting_id_email",
                schema: "meeting",
                table: "invitees",
                columns: new[] { "tenant_id", "meeting_id", "email" },
                unique: true,
                filter: "email IS NOT NULL AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_invitees_tenant_id_meeting_id_user_id",
                schema: "meeting",
                table: "invitees",
                columns: new[] { "tenant_id", "meeting_id", "user_id" },
                unique: true,
                filter: "user_id IS NOT NULL AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_invitees_tenant_id_user_id",
                schema: "meeting",
                table: "invitees",
                columns: new[] { "tenant_id", "user_id" });

            migrationBuilder.CreateIndex(
                name: "ix_meetings_join_code",
                schema: "meeting",
                table: "meetings",
                column: "join_code",
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_meetings_tenant_id",
                schema: "meeting",
                table: "meetings",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_meetings_tenant_id_conversation_id",
                schema: "meeting",
                table: "meetings",
                columns: new[] { "tenant_id", "conversation_id" });

            migrationBuilder.CreateIndex(
                name: "ix_meetings_tenant_id_start_at",
                schema: "meeting",
                table: "meetings",
                columns: new[] { "tenant_id", "start_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "invitees",
                schema: "meeting");

            migrationBuilder.DropTable(
                name: "meetings",
                schema: "meeting");
        }
    }
}

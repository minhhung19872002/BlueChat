using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Webinars : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "join_url",
                schema: "meeting",
                table: "invitation_mails",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "webinar_registrations",
                schema: "meeting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    meeting_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    answers = table.Column<string>(type: "jsonb", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    token_hash = table.Column<byte[]>(type: "bytea", maxLength: 32, nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_webinar_registrations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "webinars",
                schema: "meeting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    meeting_id = table.Column<Guid>(type: "uuid", nullable: false),
                    @public = table.Column<bool>(name: "public", type: "boolean", nullable: false),
                    capacity = table.Column<int>(type: "integer", nullable: true),
                    require_approval = table.Column<bool>(type: "boolean", nullable: false),
                    waitlist = table.Column<bool>(type: "boolean", nullable: false),
                    questions = table.Column<string>(type: "jsonb", nullable: false),
                    registration_open = table.Column<bool>(type: "boolean", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_webinars", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_webinar_registrations_tenant_id",
                schema: "meeting",
                table: "webinar_registrations",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_webinar_registrations_tenant_id_meeting_id_email",
                schema: "meeting",
                table: "webinar_registrations",
                columns: new[] { "tenant_id", "meeting_id", "email" },
                unique: true,
                filter: "status <> 'Cancelled' AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_webinar_registrations_token_hash",
                schema: "meeting",
                table: "webinar_registrations",
                column: "token_hash");

            migrationBuilder.CreateIndex(
                name: "ix_webinars_tenant_id",
                schema: "meeting",
                table: "webinars",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_webinars_tenant_id_meeting_id",
                schema: "meeting",
                table: "webinars",
                columns: new[] { "tenant_id", "meeting_id" },
                unique: true,
                filter: "deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "webinar_registrations",
                schema: "meeting");

            migrationBuilder.DropTable(
                name: "webinars",
                schema: "meeting");

            migrationBuilder.DropColumn(
                name: "join_url",
                schema: "meeting",
                table: "invitation_mails");
        }
    }
}

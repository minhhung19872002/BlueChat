using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MeetingPollDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "poll_drafts",
                schema: "meeting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    meeting_id = table.Column<Guid>(type: "uuid", nullable: false),
                    question = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    options = table.Column<string>(type: "text", nullable: false),
                    multiple_selections = table.Column<bool>(type: "boolean", nullable: false),
                    record_names = table.Column<bool>(type: "boolean", nullable: false),
                    share_results = table.Column<bool>(type: "boolean", nullable: false),
                    launched_message_id = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_poll_drafts", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_poll_drafts_tenant_id",
                schema: "meeting",
                table: "poll_drafts",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_poll_drafts_tenant_id_meeting_id_created_at",
                schema: "meeting",
                table: "poll_drafts",
                columns: new[] { "tenant_id", "meeting_id", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "poll_drafts",
                schema: "meeting");
        }
    }
}

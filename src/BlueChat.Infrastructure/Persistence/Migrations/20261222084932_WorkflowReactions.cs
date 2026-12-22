using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WorkflowReactions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "anyone",
                schema: "chat",
                table: "workflows",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "emoji",
                schema: "chat",
                table: "workflows",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "first_only",
                schema: "chat",
                table: "workflows",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "forward_channel_id",
                schema: "chat",
                table: "workflows",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "forward_conversation_id",
                schema: "chat",
                table: "workflows",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "forward_team_id",
                schema: "chat",
                table: "workflows",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "start",
                schema: "chat",
                table: "workflows",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Schedule");

            migrationBuilder.CreateTable(
                name: "workflow_runs",
                schema: "chat",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workflow_id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reactor_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ran_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_workflow_runs", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_workflows_tenant_id_conversation_id_channel_id",
                schema: "chat",
                table: "workflows",
                columns: new[] { "tenant_id", "conversation_id", "channel_id" },
                filter: "start = 'Reaction' AND enabled AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_workflow_runs_created_at",
                schema: "chat",
                table: "workflow_runs",
                column: "created_at",
                filter: "ran_at IS NULL AND deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_workflow_runs_tenant_id",
                schema: "chat",
                table: "workflow_runs",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_workflow_runs_tenant_id_workflow_id_message_id_reactor_id",
                schema: "chat",
                table: "workflow_runs",
                columns: new[] { "tenant_id", "workflow_id", "message_id", "reactor_id" },
                unique: true,
                filter: "deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "workflow_runs",
                schema: "chat");

            migrationBuilder.DropIndex(
                name: "ix_workflows_tenant_id_conversation_id_channel_id",
                schema: "chat",
                table: "workflows");

            migrationBuilder.DropColumn(
                name: "anyone",
                schema: "chat",
                table: "workflows");

            migrationBuilder.DropColumn(
                name: "emoji",
                schema: "chat",
                table: "workflows");

            migrationBuilder.DropColumn(
                name: "first_only",
                schema: "chat",
                table: "workflows");

            migrationBuilder.DropColumn(
                name: "forward_channel_id",
                schema: "chat",
                table: "workflows");

            migrationBuilder.DropColumn(
                name: "forward_conversation_id",
                schema: "chat",
                table: "workflows");

            migrationBuilder.DropColumn(
                name: "forward_team_id",
                schema: "chat",
                table: "workflows");

            migrationBuilder.DropColumn(
                name: "start",
                schema: "chat",
                table: "workflows");
        }
    }
}

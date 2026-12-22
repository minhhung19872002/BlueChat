using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WorkflowKeywords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_workflows_tenant_id_conversation_id_channel_id",
                schema: "chat",
                table: "workflows");

            migrationBuilder.AddColumn<string>(
                name: "keywords",
                schema: "chat",
                table: "workflows",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_workflows_tenant_id_conversation_id_channel_id",
                schema: "chat",
                table: "workflows",
                columns: new[] { "tenant_id", "conversation_id", "channel_id" },
                filter: "start <> 'Schedule' AND enabled AND deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_workflows_tenant_id_conversation_id_channel_id",
                schema: "chat",
                table: "workflows");

            migrationBuilder.DropColumn(
                name: "keywords",
                schema: "chat",
                table: "workflows");

            migrationBuilder.CreateIndex(
                name: "ix_workflows_tenant_id_conversation_id_channel_id",
                schema: "chat",
                table: "workflows",
                columns: new[] { "tenant_id", "conversation_id", "channel_id" },
                filter: "start = 'Reaction' AND enabled AND deleted_at IS NULL");
        }
    }
}

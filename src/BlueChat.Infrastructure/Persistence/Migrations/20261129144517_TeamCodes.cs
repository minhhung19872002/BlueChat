using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TeamCodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "join_code",
                schema: "team",
                table: "teams",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_teams_tenant_id_join_code",
                schema: "team",
                table: "teams",
                columns: new[] { "tenant_id", "join_code" },
                unique: true,
                filter: "join_code IS NOT NULL AND deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_teams_tenant_id_join_code",
                schema: "team",
                table: "teams");

            migrationBuilder.DropColumn(
                name: "join_code",
                schema: "team",
                table: "teams");
        }
    }
}

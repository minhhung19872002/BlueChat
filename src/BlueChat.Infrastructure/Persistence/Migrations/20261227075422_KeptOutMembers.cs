using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class KeptOutMembers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_team_members_tenant_id",
                schema: "team",
                table: "team_members");

            migrationBuilder.AddColumn<bool>(
                name: "kept_out",
                schema: "team",
                table: "team_members",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "ix_team_members_tenant_id",
                schema: "team",
                table: "team_members",
                column: "tenant_id",
                filter: "kept_out");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_team_members_tenant_id",
                schema: "team",
                table: "team_members");

            migrationBuilder.DropColumn(
                name: "kept_out",
                schema: "team",
                table: "team_members");

            migrationBuilder.CreateIndex(
                name: "ix_team_members_tenant_id",
                schema: "team",
                table: "team_members",
                column: "tenant_id");
        }
    }
}

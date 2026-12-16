using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BlueChat.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BreakoutManagers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "breakout_controller_id",
                schema: "meeting",
                table: "meetings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<List<Guid>>(
                name: "breakout_manager_ids",
                schema: "meeting",
                table: "meetings",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'::uuid[]");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "breakout_controller_id",
                schema: "meeting",
                table: "meetings");

            migrationBuilder.DropColumn(
                name: "breakout_manager_ids",
                schema: "meeting",
                table: "meetings");
        }
    }
}

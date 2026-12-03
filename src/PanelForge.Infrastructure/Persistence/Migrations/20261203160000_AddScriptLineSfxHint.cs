using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddScriptLineSfxHint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "sfx_entry_id",
                table: "script_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "sfx_font_family",
                table: "script_lines",
                type: "varchar(80)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "sfx_size_level",
                table: "script_lines",
                type: "varchar(4)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_script_lines_sfx_entry_id",
                table: "script_lines",
                column: "sfx_entry_id");

            migrationBuilder.AddForeignKey(
                name: "FK_script_lines_sfx_entries_sfx_entry_id",
                table: "script_lines",
                column: "sfx_entry_id",
                principalTable: "sfx_entries",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_script_lines_sfx_entries_sfx_entry_id",
                table: "script_lines");

            migrationBuilder.DropIndex(
                name: "IX_script_lines_sfx_entry_id",
                table: "script_lines");

            migrationBuilder.DropColumn(
                name: "sfx_entry_id",
                table: "script_lines");

            migrationBuilder.DropColumn(
                name: "sfx_font_family",
                table: "script_lines");

            migrationBuilder.DropColumn(
                name: "sfx_size_level",
                table: "script_lines");
        }
    }
}

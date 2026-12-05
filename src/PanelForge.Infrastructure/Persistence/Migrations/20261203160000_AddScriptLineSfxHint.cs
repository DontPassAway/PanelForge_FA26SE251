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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "sfx_font_family",
                table: "script_lines");

            migrationBuilder.DropColumn(
                name: "sfx_size_level",
                table: "script_lines");
        }
    }
}

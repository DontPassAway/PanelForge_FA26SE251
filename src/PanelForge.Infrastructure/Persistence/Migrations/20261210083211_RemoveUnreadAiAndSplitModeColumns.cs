using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemoveUnreadAiAndSplitModeColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "is_enabled",
                table: "workspace_ai_configs");

            migrationBuilder.DropColumn(
                name: "ai_enabled_by_default",
                table: "quota_policies");

            migrationBuilder.DropColumn(
                name: "split_mode",
                table: "chapters");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_enabled",
                table: "workspace_ai_configs",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "ai_enabled_by_default",
                table: "quota_policies",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "split_mode",
                table: "chapters",
                type: "varchar(20)",
                nullable: true);
        }
    }
}

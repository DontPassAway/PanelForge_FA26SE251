using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAiImageDraftSelfCheck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_auto_fix",
                table: "ai_image_drafts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "self_check_status",
                table: "ai_image_drafts",
                type: "varchar(20)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_ai_image_drafts_self_check_open",
                table: "ai_image_drafts",
                column: "self_check_status",
                filter: "self_check_status IN ('Pending', 'Checking')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_ai_image_drafts_self_check_open",
                table: "ai_image_drafts");

            migrationBuilder.DropColumn(
                name: "is_auto_fix",
                table: "ai_image_drafts");

            migrationBuilder.DropColumn(
                name: "self_check_status",
                table: "ai_image_drafts");
        }
    }
}

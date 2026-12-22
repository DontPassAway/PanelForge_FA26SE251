using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddChapterTargetPageCount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "target_page_count",
                table: "chapters",
                type: "integer",
                nullable: false,
                defaultValue: 20);

            migrationBuilder.AddCheckConstraint(
                name: "ck_chapters_target_page_count",
                table: "chapters",
                sql: "target_page_count BETWEEN 1 AND 100");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_chapters_target_page_count",
                table: "chapters");

            migrationBuilder.DropColumn(
                name: "target_page_count",
                table: "chapters");
        }
    }
}

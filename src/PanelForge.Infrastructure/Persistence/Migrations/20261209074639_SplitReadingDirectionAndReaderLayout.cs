using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SplitReadingDirectionAndReaderLayout : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "reader_layout",
                table: "series",
                type: "varchar(20)",
                nullable: false,
                defaultValue: "Paged");

            // Quyết định 2026-12-09: "Dọc" chỉ là cách hiển thị. Series Dọc giữ cuộn dọc, sản xuất theo trái → phải.
            migrationBuilder.Sql("""
                UPDATE series SET reader_layout = 'VerticalScroll', reading_direction = 'LeftToRight'
                WHERE reading_direction = 'Vertical';
                UPDATE ai_workflow_runs SET reading_direction = 'LeftToRight' WHERE reading_direction = 'Vertical';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE series SET reading_direction = 'Vertical' WHERE reader_layout = 'VerticalScroll';");

            migrationBuilder.DropColumn(
                name: "reader_layout",
                table: "series");
        }
    }
}

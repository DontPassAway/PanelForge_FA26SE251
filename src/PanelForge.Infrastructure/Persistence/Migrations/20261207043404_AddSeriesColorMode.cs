using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSeriesColorMode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "color_first_page_count",
                table: "series",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "color_mode",
                table: "series",
                type: "varchar(20)",
                nullable: false,
                defaultValue: "Monochrome");

            // Series cũ: Color đang bật trong pipeline riêng của Series thì là "có màu", còn lại giữ đen trắng.
            migrationBuilder.Sql("""
                UPDATE series s SET color_mode = 'FullColor'
                WHERE EXISTS (
                    SELECT 1 FROM pipeline_stages st
                    JOIN pipeline_definitions d ON d.id = st.pipeline_definition_id
                    WHERE d.series_id = s.id AND lower(st.slug) = 'color' AND st.is_enabled);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "color_first_page_count",
                table: "series");

            migrationBuilder.DropColumn(
                name: "color_mode",
                table: "series");
        }
    }
}

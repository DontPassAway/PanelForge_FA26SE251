using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FixSeriesReleaseLanguages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "release_languages",
                table: "series",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[\"vi\",\"en\",\"ja\"]'::jsonb",
                oldClrType: typeof(string),
                oldType: "jsonb",
                oldDefaultValueSql: "'[\"vi\",\"en\"]'::jsonb");

            // Quyết định 2026-12-10: mọi Series phát hành Việt, Anh, Nhật. Ấn bản thiếu được tạo khi làm việc (EditionWorkGuard).
            migrationBuilder.Sql("""UPDATE series SET release_languages = '["vi","en","ja"]'::jsonb;""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "release_languages",
                table: "series",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[\"vi\",\"en\"]'::jsonb",
                oldClrType: typeof(string),
                oldType: "jsonb",
                oldDefaultValueSql: "'[\"vi\",\"en\",\"ja\"]'::jsonb");
        }
    }
}

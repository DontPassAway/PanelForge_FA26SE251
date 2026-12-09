using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPipelineStageAiImageTool : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ai_image_tool",
                table: "pipeline_stages",
                type: "varchar(20)",
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<bool>(
                name: "ai_pixels_in_final",
                table: "pipeline_stages",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Giữ thumbnail AI đang chạy: mỗi pipeline gắn Tạo ảnh từ chữ cho bước vẽ đầu (thumbnail hoặc pencil).
            // Lên nét / Tô phẳng không tự bật cho pipeline cũ: Producer gắn trong cấu hình pipeline.
            migrationBuilder.Sql(@"UPDATE pipeline_stages SET ai_image_tool = 'TextToImage' WHERE id IN (
                SELECT DISTINCT ON (pipeline_definition_id) id FROM pipeline_stages
                WHERE slug IN ('thumbnail', 'pencil') ORDER BY pipeline_definition_id, stage_order);");
            migrationBuilder.Sql("UPDATE pipeline_stages SET ai_pixels_in_final = true WHERE slug IN ('ink', 'color', 'letter', 'lettering');");
            migrationBuilder.Sql("ALTER TABLE pipeline_stages ALTER COLUMN ai_image_tool DROP DEFAULT;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ai_image_tool",
                table: "pipeline_stages");

            migrationBuilder.DropColumn(
                name: "ai_pixels_in_final",
                table: "pipeline_stages");
        }
    }
}

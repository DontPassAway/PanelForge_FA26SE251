using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSeriesAiImageLevelAndArtworkAiSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ai_image_level",
                table: "series",
                type: "varchar(20)",
                nullable: false,
                defaultValue: "DraftPerStep");

            // Series đã có giữ nguyên hành vi (thumbnail AI đang chạy); Series mới do code đặt Off nên bỏ default của cột
            migrationBuilder.Sql("ALTER TABLE series ALTER COLUMN ai_image_level DROP DEFAULT;");

            migrationBuilder.AddColumn<Guid>(
                name: "source_ai_suggestion_id",
                table: "asset_references",
                type: "uuid",
                nullable: true);

            // Version thumbnail đã Accept trước đây chỉ có dấu vết ở tên file "ai-thumbnail-{suggestionId:N}"
            migrationBuilder.Sql(@"UPDATE asset_references SET source_ai_suggestion_id = substring(file_name from 14)::uuid
                WHERE file_name ~ '^ai-thumbnail-[0-9a-f]{32}$';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ai_image_level",
                table: "series");

            migrationBuilder.DropColumn(
                name: "source_ai_suggestion_id",
                table: "asset_references");
        }
    }
}

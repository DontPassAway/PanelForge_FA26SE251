using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AssetUniqueHashIgnoreDeleted : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_assets_workspace_sha256",
                table: "assets");

            migrationBuilder.CreateIndex(
                name: "ix_assets_workspace_sha256",
                table: "assets",
                columns: new[] { "workspace_id", "sha256" },
                unique: true,
                filter: "is_deleted = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Lưu ý: nếu đã có Asset xoá mềm và Asset còn sống cùng (workspace_id, sha256), tạo lại index duy nhất toàn bảng sẽ lỗi.
            // Không tự xoá dữ liệu: người vận hành phải xử lý các dòng trùng trước khi Down.
            migrationBuilder.DropIndex(
                name: "ix_assets_workspace_sha256",
                table: "assets");

            migrationBuilder.CreateIndex(
                name: "ix_assets_workspace_sha256",
                table: "assets",
                columns: new[] { "workspace_id", "sha256" },
                unique: true);
        }
    }
}

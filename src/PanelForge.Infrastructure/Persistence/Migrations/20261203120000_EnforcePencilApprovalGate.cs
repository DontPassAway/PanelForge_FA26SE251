using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Quyết định 2026-11-29 + BR-34: Pencil luôn là cổng Editor duyệt. Template mới đã có cổng, pipeline clone trước đó
    /// còn tắt nên bật lại. Ô Pencil đã tự duyệt giữ nguyên trạng thái (Kiên chốt 03/12).
    /// </summary>
    public partial class EnforcePencilApprovalGate : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "UPDATE pipeline_stages SET is_approval_gate = TRUE, updated_at = now() " +
                "WHERE lower(slug) = 'pencil' AND is_approval_gate = FALSE;");
        }

        // Không khôi phục được series nào trước đó tắt cổng; Down để trống có chủ đích.
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}

using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Quyết định 2026-12-10: duyệt hết trang thì mở ô duyệt cả chương; Producer giao cho Editor hoặc tự duyệt.
    /// Chỉ đổi dữ liệu, không đổi model: bật lại công đoạn "review" cấp chương của mọi Series (trước đây tắt mặc định)
    /// và sinh ô còn thiếu cho chương đang sản xuất, như GenerateStageTasks sẽ làm.
    /// </summary>
    [DbContext(typeof(PanelForgeDbContext))]
    [Migration("20261210120000_EnableChapterReviewStage")]
    public partial class EnableChapterReviewStage : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE pipeline_stages
                SET is_enabled = true, updated_at = now()
                WHERE slug = 'review' AND is_initial = false AND is_terminal = false
                  AND is_enabled = false AND is_deleted = false;
                """);

            migrationBuilder.Sql("""
                INSERT INTO stage_tasks (id, series_id, chapter_id, pipeline_stage_id, page_id, status, created_at, created_by,
                                         is_deleted, flagged_panel_ids, is_input_outdated, rework_round)
                SELECT gen_random_uuid(), c.series_id, c.id, ps.id, NULL, 'Unassigned', now(), 'migration:EnableChapterReviewStage',
                       false, '{}'::uuid[], false, 0
                FROM chapters c
                JOIN pipeline_definitions pd ON pd.series_id = c.series_id
                JOIN pipeline_stages ps ON ps.pipeline_definition_id = pd.id
                WHERE c.status = 'InProduction' AND c.is_deleted = false
                  AND ps.slug = 'review' AND ps.is_enabled = true AND ps.is_deleted = false
                  AND ps.is_initial = false AND ps.is_terminal = false
                  AND NOT EXISTS (
                      SELECT 1 FROM stage_tasks t
                      WHERE t.chapter_id = c.id AND t.pipeline_stage_id = ps.id AND t.page_id IS NULL AND t.is_deleted = false);
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM stage_tasks
                WHERE created_by = 'migration:EnableChapterReviewStage' AND status = 'Unassigned' AND lot_id IS NULL;
                """);
        }
    }
}

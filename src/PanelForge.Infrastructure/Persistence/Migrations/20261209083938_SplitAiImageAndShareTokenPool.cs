using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SplitAiImageAndShareTokenPool : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "used_tokens",
                table: "studio_resource_pools",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddCheckConstraint(
                name: "ck_studio_resource_pools_used_tokens_non_negative",
                table: "studio_resource_pools",
                sql: "used_tokens >= 0");

            // 1. AI sinh ảnh tách sang nhánh feature/ai-image (Kiên, 2026-12-09): lưu mức đang bật rồi đưa mọi Series về Off.
            //    Nhánh đó có migration đọc bảng này để bật lại đúng các Series cũ.
            migrationBuilder.Sql("""
                CREATE TABLE IF NOT EXISTS series_ai_image_backup (
                    series_id uuid PRIMARY KEY REFERENCES series(id) ON DELETE CASCADE,
                    ai_image_level varchar(20) NOT NULL,
                    ai_review_mode varchar(20) NOT NULL,
                    backed_up_at timestamptz NOT NULL DEFAULT now());
                COMMENT ON TABLE series_ai_image_backup IS 'Mức AI sinh ảnh của Series trước khi tách tính năng (2026-12-09). Chỉ nhánh feature/ai-image đọc.';
                INSERT INTO series_ai_image_backup (series_id, ai_image_level, ai_review_mode)
                SELECT id, ai_image_level, ai_review_mode FROM series WHERE ai_image_level <> 'Off'
                ON CONFLICT (series_id) DO NOTHING;
                UPDATE series SET ai_image_level = 'Off' WHERE ai_image_level <> 'Off';
                """);

            // 2. Token dùng chung kho của chủ Studio (D12 sửa 2026-12-09): kho đếm phần các Studio đã dùng
            //    (token mua một lần cộng dồn, Studio theo tháng lấy số tháng này), rồi mọi Studio của chủ kho chuyển sang kho chung.
            migrationBuilder.Sql("""
                UPDATE studio_resource_pools p
                SET used_tokens = LEAST(p.tokens, COALESCE((
                    SELECT SUM(c.used_tokens_current_month)
                    FROM workspace_ai_configs c
                    JOIN studio_workspaces w ON w.id = c.workspace_id
                    WHERE w.owner_id = p.owner_id AND NOT w.is_deleted), 0))
                WHERE NOT p.is_deleted;
                UPDATE workspace_ai_configs c
                SET is_prepaid_token_budget = true, monthly_token_quota = 0
                FROM studio_workspaces w
                JOIN studio_resource_pools p ON p.owner_id = w.owner_id AND NOT p.is_deleted
                WHERE c.workspace_id = w.id;
                """);

            // 3. Điền tuyến còn trống từ cấu hình cũ (plan 24 AIP-01 ghi nhưng migration AddAiRoutes chưa làm).
            //    Chỉ API đang bật, chưa xoá, loại Gemini/OpenAI. Tuyến đã có thì giữ nguyên.
            migrationBuilder.Sql("""
                WITH usable AS (
                    SELECT * FROM ai_provider_credentials
                    WHERE is_enabled AND NOT is_deleted AND provider_type IN ('Gemini', 'OpenAI')),
                text_pick AS (
                    SELECT COALESCE(
                        (SELECT id FROM usable WHERE is_default_text ORDER BY created_at LIMIT 1),
                        (SELECT c.provider_credential_id FROM workspace_ai_configs c JOIN usable u ON u.id = c.provider_credential_id
                         GROUP BY c.provider_credential_id ORDER BY COUNT(*) DESC, MIN(u.created_at) LIMIT 1)) AS id)
                INSERT INTO ai_routes (capability, primary_credential_id, updated_at_utc, is_enabled)
                SELECT 'Text', id, now(), true FROM text_pick WHERE id IS NOT NULL
                ON CONFLICT (capability) DO NOTHING;

                INSERT INTO ai_routes (capability, primary_credential_id, updated_at_utc, is_enabled)
                SELECT 'Image', id, now(), true FROM ai_provider_credentials
                WHERE is_enabled AND NOT is_deleted AND provider_type IN ('Gemini', 'OpenAI')
                  AND is_default_image AND image_model IS NOT NULL AND image_model <> ''
                ORDER BY created_at LIMIT 1
                ON CONFLICT (capability) DO NOTHING;

                WITH usable AS (
                    SELECT * FROM ai_provider_credentials
                    WHERE is_enabled AND NOT is_deleted AND provider_type IN ('Gemini', 'OpenAI')),
                text_route AS (
                    SELECT r.primary_credential_id AS id FROM ai_routes r JOIN usable u ON u.id = r.primary_credential_id
                    WHERE r.capability = 'Text'),
                series_type AS (
                    SELECT CASE primary_provider WHEN 2 THEN 'Gemini' ELSE 'OpenAI' END AS provider_type
                    FROM series_translation_configs WHERE primary_provider IN (2, 3)
                    GROUP BY 1 ORDER BY COUNT(*) DESC LIMIT 1),
                pick AS (
                    SELECT COALESCE(
                        (SELECT u.id FROM usable u JOIN series_type t ON t.provider_type = u.provider_type
                         ORDER BY (u.id = (SELECT id FROM text_route)) IS TRUE DESC, u.created_at LIMIT 1),
                        (SELECT id FROM text_route)) AS id)
                INSERT INTO ai_routes (capability, primary_credential_id, updated_at_utc, is_enabled)
                SELECT 'Translation', id, now(), true FROM pick WHERE id IS NOT NULL
                ON CONFLICT (capability) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Tuyến đã điền và cờ kho chung giữ nguyên (Admin có thể đã sửa); chỉ trả mức AI ảnh của Series.
            migrationBuilder.Sql("""
                UPDATE series s SET ai_image_level = b.ai_image_level, ai_review_mode = b.ai_review_mode
                FROM series_ai_image_backup b WHERE b.series_id = s.id;
                DROP TABLE IF EXISTS series_ai_image_backup;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_studio_resource_pools_used_tokens_non_negative",
                table: "studio_resource_pools");

            migrationBuilder.DropColumn(
                name: "used_tokens",
                table: "studio_resource_pools");
        }
    }
}

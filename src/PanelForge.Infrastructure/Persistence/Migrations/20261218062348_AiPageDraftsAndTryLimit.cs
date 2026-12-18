using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AiPageDraftsAndTryLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_ai_image_drafts_target",
                table: "ai_image_drafts");

            // Down giữ các cột để không mất dữ liệu. Up lại chỉ bổ sung cột còn thiếu.
            migrationBuilder.Sql("""
                ALTER TABLE series ADD COLUMN IF NOT EXISTS ai_tries_per_page_stage integer NOT NULL DEFAULT 5;
                ALTER TABLE ai_image_draft_downloads ALTER COLUMN panel_id DROP NOT NULL;
                ALTER TABLE asset_references ADD COLUMN IF NOT EXISTS ai_draft_hash_checked boolean NOT NULL DEFAULT false;
                ALTER TABLE ai_image_drafts
                    ADD COLUMN IF NOT EXISTS kind integer NOT NULL DEFAULT 0,
                    ADD COLUMN IF NOT EXISTS geometry_snapshot jsonb,
                    ADD COLUMN IF NOT EXISTS layout_hash varchar(64),
                    ADD COLUMN IF NOT EXISTS canvas_transform jsonb,
                    ADD COLUMN IF NOT EXISTS check_result jsonb,
                    ADD COLUMN IF NOT EXISTS base_reference_id uuid,
                    ADD COLUMN IF NOT EXISTS patch_panel_id uuid,
                    ADD COLUMN IF NOT EXISTS input_source_reference_ids jsonb NOT NULL DEFAULT '[]'::jsonb,
                    ADD COLUMN IF NOT EXISTS reserved_tokens bigint NOT NULL DEFAULT 0,
                    ADD COLUMN IF NOT EXISTS reservation_settled boolean NOT NULL DEFAULT true,
                    ADD COLUMN IF NOT EXISTS counts_toward_try_limit boolean NOT NULL DEFAULT false;

                UPDATE ai_image_drafts SET kind = 3 WHERE bible_entry_id IS NOT NULL AND kind = 0;
                """);

            migrationBuilder.AddCheckConstraint(
                name: "ck_series_ai_tries_per_page_stage",
                table: "series",
                sql: "ai_tries_per_page_stage BETWEEN 1 AND 50");

            migrationBuilder.CreateIndex(
                name: "IX_ai_image_drafts_base_reference_id",
                table: "ai_image_drafts",
                column: "base_reference_id");

            migrationBuilder.CreateIndex(
                name: "ix_ai_image_drafts_page_stage_kind",
                table: "ai_image_drafts",
                columns: new[] { "page_id", "pipeline_stage_id", "kind" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_image_drafts_patch_panel_id",
                table: "ai_image_drafts",
                column: "patch_panel_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_ai_image_drafts_kind",
                table: "ai_image_drafts",
                sql: "((kind = 0 AND panel_id IS NOT NULL) OR (kind = 3 AND bible_entry_id IS NOT NULL) OR (kind IN (1, 2) AND panel_id IS NULL AND bible_entry_id IS NULL)) AND ((kind = 2 AND base_reference_id IS NOT NULL AND patch_panel_id IS NOT NULL) OR (kind <> 2 AND base_reference_id IS NULL AND patch_panel_id IS NULL))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_ai_image_drafts_target",
                table: "ai_image_drafts",
                sql: "(chapter_id IS NOT NULL AND page_id IS NOT NULL AND bible_entry_id IS NULL) OR (chapter_id IS NULL AND page_id IS NULL AND panel_id IS NULL AND bible_entry_id IS NOT NULL)");

            migrationBuilder.AddForeignKey(
                name: "FK_ai_image_drafts_asset_references_base_reference_id",
                table: "ai_image_drafts",
                column: "base_reference_id",
                principalTable: "asset_references",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ai_image_drafts_panels_patch_panel_id",
                table: "ai_image_drafts",
                column: "patch_panel_id",
                principalTable: "panels",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ai_image_drafts_asset_references_base_reference_id",
                table: "ai_image_drafts");

            migrationBuilder.DropForeignKey(
                name: "FK_ai_image_drafts_panels_patch_panel_id",
                table: "ai_image_drafts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_series_ai_tries_per_page_stage",
                table: "series");

            migrationBuilder.DropIndex(
                name: "IX_ai_image_drafts_base_reference_id",
                table: "ai_image_drafts");

            migrationBuilder.DropIndex(
                name: "ix_ai_image_drafts_page_stage_kind",
                table: "ai_image_drafts");

            migrationBuilder.DropIndex(
                name: "IX_ai_image_drafts_patch_panel_id",
                table: "ai_image_drafts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_ai_image_drafts_kind",
                table: "ai_image_drafts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_ai_image_drafts_target",
                table: "ai_image_drafts");

            // Giữ panel_id nullable vì lượt tải Page/Patch không có panel. Giữ cả ai_draft_hash_checked
            // và các cột nháp để không mất lịch sử đối chiếu hoặc quyết toán khi nâng cấp lại.
            migrationBuilder.Sql("""
                ALTER TABLE ai_image_drafts ADD CONSTRAINT ck_ai_image_drafts_target CHECK (
                    (chapter_id IS NOT NULL AND page_id IS NOT NULL AND panel_id IS NOT NULL AND bible_entry_id IS NULL)
                    OR (chapter_id IS NULL AND page_id IS NULL AND panel_id IS NULL AND bible_entry_id IS NOT NULL)
                ) NOT VALID;
                """);
        }
    }
}

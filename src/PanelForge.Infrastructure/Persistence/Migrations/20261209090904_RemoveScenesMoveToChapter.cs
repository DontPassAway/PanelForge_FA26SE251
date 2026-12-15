using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// TASK-74.4: bỏ hẳn Scene (quyết định 2026-12-09). Dòng kịch bản chuyển sang chương: script_lines.scene_id được
    /// backfill bằng chapter_id của Scene rồi đổi tên thành chapter_id. content_revisions đánh lại version_number theo
    /// (chapter_id, kind) vì trước đây số đếm theo từng Scene và sẽ trùng khi gộp. Các bảng khác đã có chapter_id nên chỉ bỏ scene_id.
    /// </summary>
    public partial class RemoveScenesMoveToChapter : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(name: "FK_ai_workflow_runs_scenes_scene_id", table: "ai_workflow_runs");
            migrationBuilder.DropForeignKey(name: "FK_content_revisions_scenes_scene_id", table: "content_revisions");
            migrationBuilder.DropForeignKey(name: "FK_panels_scenes_scene_id", table: "panels");
            migrationBuilder.DropForeignKey(name: "FK_script_lines_scenes_scene_id", table: "script_lines");

            // Backfill trước khi xoá scenes: scene_id của dòng mang chapter_id của Scene (cột sau đó đổi tên thành chapter_id).
            migrationBuilder.Sql(
                "UPDATE script_lines l SET scene_id = s.chapter_id FROM scenes s WHERE s.id = l.scene_id;");

            migrationBuilder.DropIndex(name: "ux_content_revisions_scene_kind_version", table: "content_revisions");

            // Version mỗi Scene → version mỗi chương; giữ thứ tự tạo, id và chuỗi previous_revision_id không đổi.
            migrationBuilder.Sql(@"
UPDATE content_revisions r SET version_number = n.rn
FROM (SELECT id, ROW_NUMBER() OVER (PARTITION BY chapter_id, kind ORDER BY created_at, version_number, id) AS rn
      FROM content_revisions) n
WHERE n.id = r.id AND r.version_number <> n.rn;");

            migrationBuilder.DropTable(name: "scenes");

            migrationBuilder.DropIndex(name: "ix_panels_scene", table: "panels");
            migrationBuilder.DropIndex(name: "IX_ai_workflow_runs_scene_id", table: "ai_workflow_runs");

            migrationBuilder.DropColumn(name: "scene_id", table: "script_comments");
            migrationBuilder.DropColumn(name: "scene_id", table: "panels");
            migrationBuilder.DropColumn(name: "scene_id", table: "content_revisions");
            migrationBuilder.DropColumn(name: "scene_id", table: "consistency_findings");
            migrationBuilder.DropColumn(name: "scene_id", table: "change_requests");
            migrationBuilder.DropColumn(name: "scene_id", table: "ai_workflow_runs");
            migrationBuilder.DropColumn(name: "scene_id", table: "ai_suggestions");

            migrationBuilder.RenameColumn(name: "scene_id", table: "script_lines", newName: "chapter_id");
            migrationBuilder.RenameIndex(
                name: "ix_script_lines_scene_order", table: "script_lines", newName: "ix_script_lines_chapter_order");

            migrationBuilder.CreateIndex(
                name: "ux_content_revisions_chapter_kind_version",
                table: "content_revisions",
                columns: new[] { "chapter_id", "kind", "version_number" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_script_lines_chapters_chapter_id",
                table: "script_lines",
                column: "chapter_id",
                principalTable: "chapters",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <summary>Khôi phục cấu trúc cũ với một Scene mặc định cho mỗi chương; neo cảnh cũ của Panel/finding/góp ý không lấy lại được.</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(name: "FK_script_lines_chapters_chapter_id", table: "script_lines");
            migrationBuilder.DropIndex(name: "ux_content_revisions_chapter_kind_version", table: "content_revisions");

            migrationBuilder.CreateTable(
                name: "scenes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    chapter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    default_narration_mode = table.Column<string>(type: "varchar(30)", nullable: false, defaultValue: "Present"),
                    deleted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    deleted_by = table.Column<string>(type: "text", nullable: true),
                    heading = table.Column<string>(type: "varchar(500)", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    scene_number = table.Column<int>(type: "int", nullable: false),
                    summary = table.Column<string>(type: "text", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    updated_by = table.Column<string>(type: "text", nullable: true),
                    version = table.Column<int>(type: "int", nullable: false, defaultValue: 0)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_scenes", x => x.id);
                    table.ForeignKey(
                        name: "FK_scenes_chapters_chapter_id",
                        column: x => x.chapter_id,
                        principalTable: "chapters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.Sql(@"
INSERT INTO scenes (id, chapter_id, created_at, is_deleted, scene_number, default_narration_mode, version)
SELECT gen_random_uuid(), c.id, now(), false, 1, 'Present', 0 FROM chapters c;");

            migrationBuilder.Sql("UPDATE script_lines l SET chapter_id = s.id FROM scenes s WHERE s.chapter_id = l.chapter_id;");
            migrationBuilder.RenameColumn(name: "chapter_id", table: "script_lines", newName: "scene_id");
            migrationBuilder.RenameIndex(
                name: "ix_script_lines_chapter_order", table: "script_lines", newName: "ix_script_lines_scene_order");

            migrationBuilder.AddColumn<Guid>(name: "scene_id", table: "script_comments", type: "uuid", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "scene_id", table: "panels", type: "uuid", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "scene_id", table: "content_revisions", type: "uuid", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "scene_id", table: "consistency_findings", type: "uuid", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "scene_id", table: "change_requests", type: "uuid", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "scene_id", table: "ai_workflow_runs", type: "uuid", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "scene_id", table: "ai_suggestions", type: "uuid", nullable: true);

            migrationBuilder.Sql(@"
UPDATE content_revisions r SET scene_id = s.id FROM scenes s WHERE s.chapter_id = r.chapter_id;
UPDATE ai_suggestions a SET scene_id = COALESCE(s.id, '00000000-0000-0000-0000-000000000000')
FROM chapters c LEFT JOIN scenes s ON s.chapter_id = c.id WHERE c.id = a.chapter_id;
UPDATE ai_workflow_runs r SET scene_id = s.id FROM scenes s WHERE s.chapter_id = r.chapter_id;");

            migrationBuilder.AlterColumn<Guid>(name: "scene_id", table: "content_revisions", type: "uuid", nullable: false,
                oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);
            migrationBuilder.Sql("UPDATE ai_suggestions SET scene_id = '00000000-0000-0000-0000-000000000000' WHERE scene_id IS NULL;");
            migrationBuilder.AlterColumn<Guid>(name: "scene_id", table: "ai_suggestions", type: "uuid", nullable: false,
                oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);

            migrationBuilder.CreateIndex(name: "ix_panels_scene", table: "panels", column: "scene_id");
            migrationBuilder.CreateIndex(
                name: "ux_content_revisions_scene_kind_version",
                table: "content_revisions",
                columns: new[] { "scene_id", "kind", "version_number" },
                unique: true);
            migrationBuilder.CreateIndex(name: "IX_ai_workflow_runs_scene_id", table: "ai_workflow_runs", column: "scene_id");
            migrationBuilder.CreateIndex(
                name: "ix_scenes_chapter_number",
                table: "scenes",
                columns: new[] { "chapter_id", "scene_number" },
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.AddForeignKey(name: "FK_ai_workflow_runs_scenes_scene_id", table: "ai_workflow_runs",
                column: "scene_id", principalTable: "scenes", principalColumn: "id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_content_revisions_scenes_scene_id", table: "content_revisions",
                column: "scene_id", principalTable: "scenes", principalColumn: "id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(name: "FK_panels_scenes_scene_id", table: "panels",
                column: "scene_id", principalTable: "scenes", principalColumn: "id", onDelete: ReferentialAction.SetNull);
            migrationBuilder.AddForeignKey(name: "FK_script_lines_scenes_scene_id", table: "script_lines",
                column: "scene_id", principalTable: "scenes", principalColumn: "id", onDelete: ReferentialAction.Cascade);
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Plan 41 M1: tạo series_work_slots, chép series_members và lịch sử giao việc sang khe, đổi vai nghề ở workspace_members
    /// sang Member (có bảng chụp để Down). Chưa xoá series_members (M2).
    /// </summary>
    public partial class AddSeriesWorkSlots : Migration
    {
        private const string Marker = "migration:AddSeriesWorkSlots";
        private const string SystemUser = "00000000-0000-0000-0000-000000000000";
        private const string Backup = "_bak_workspace_member_roles_20261226";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "series_work_slots",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_type = table.Column<string>(type: "varchar(20)", nullable: false),
                    is_default = table.Column<bool>(type: "boolean", nullable: false),
                    started_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    ended_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    assigned_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    updated_by = table.Column<string>(type: "text", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    deleted_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_series_work_slots", x => x.id);
                    table.ForeignKey(
                        name: "FK_series_work_slots_series_series_id",
                        column: x => x.series_id,
                        principalTable: "series",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_series_work_slots_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_series_work_slots_active",
                table: "series_work_slots",
                columns: new[] { "series_id", "user_id", "work_type" },
                unique: true,
                filter: "ended_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_series_work_slots_series_user",
                table: "series_work_slots",
                columns: new[] { "series_id", "user_id" });

            migrationBuilder.CreateIndex(
                name: "ix_series_work_slots_user",
                table: "series_work_slots",
                column: "user_id");

            // Chép quyền cũ sang khe (plan 41 §4). Mọi dòng chép đánh dấu created_by = Marker.
            migrationBuilder.Sql($"""
                -- 1. series_members còn hiệu lực -> khe mặc định. Producer bỏ qua: quyền Producer lấy từ Studio.
                INSERT INTO series_work_slots (id, series_id, user_id, work_type, is_default, started_at, assigned_by_id, created_at, created_by, is_deleted)
                SELECT gen_random_uuid(), sm.series_id, sm.user_id,
                       CASE sm.role WHEN 'Writer' THEN 'Script' WHEN 'Artist' THEN 'Artwork' WHEN 'Letterer' THEN 'Lettering' ELSE 'Review' END,
                       true, sm.assigned_at, '{SystemUser}', now(), '{Marker}', false
                FROM series_members sm
                WHERE sm.is_deleted = false AND sm.role IN ('Writer', 'Artist', 'Letterer', 'Editor')
                ON CONFLICT (series_id, user_id, work_type) WHERE ended_at IS NULL DO NOTHING;

                -- 2. Lịch sử giao việc -> dòng không mặc định: lô ô lưới theo vai, người từng duyệt ô (dấu dính Duyệt, SWS-D5),
                --    người dịch, người vẽ thiết kế Bible.
                INSERT INTO series_work_slots (id, series_id, user_id, work_type, is_default, started_at, assigned_by_id, created_at, created_by, is_deleted)
                SELECT gen_random_uuid(), w.series_id, w.user_id, w.work_type, false, w.started_at, '{SystemUser}', now(), '{Marker}', false
                FROM (
                    SELECT l.series_id, l.assignee_user_id AS user_id,
                           CASE l.assigned_role WHEN 'Writer' THEN 'Script' WHEN 'Artist' THEN 'Artwork' WHEN 'Letterer' THEN 'Lettering' ELSE 'Review' END AS work_type,
                           min(l.created_at) AS started_at
                    FROM stage_task_lots l
                    WHERE l.is_deleted = false AND l.assigned_role IN ('Writer', 'Artist', 'Letterer', 'Editor')
                    GROUP BY 1, 2, 3
                    UNION ALL
                    SELECT t.series_id, t.reviewer_user_id, 'Review', min(t.created_at)
                    FROM stage_tasks t
                    WHERE t.reviewer_user_id IS NOT NULL AND t.is_deleted = false
                    GROUP BY 1, 2
                    UNION ALL
                    SELECT c.series_id, e.assignee_user_id, 'Translation', min(e.created_at)
                    FROM chapter_editions e JOIN chapters c ON c.id = e.chapter_id
                    WHERE e.is_deleted = false AND e.assignee_user_id IS NOT NULL AND e.opened_at IS NOT NULL AND e.status IN ('Draft', 'InReview')
                    GROUP BY 1, 2
                    UNION ALL
                    SELECT c.series_id, r.assignee_user_id, 'Translation', min(r.created_at)
                    FROM page_translation_reviews r
                    JOIN chapter_editions e ON e.id = r.edition_id
                    JOIN chapters c ON c.id = e.chapter_id
                    WHERE r.is_deleted = false AND e.is_deleted = false AND r.assignee_user_id IS NOT NULL AND e.opened_at IS NOT NULL AND e.status IN ('Draft', 'InReview')
                    GROUP BY 1, 2
                    UNION ALL
                    SELECT b.series_id, be.assigned_artist_user_id, 'Artwork', min(be.created_at)
                    FROM bible_entries be JOIN series_bibles b ON b.id = be.series_bible_id
                    WHERE be.is_deleted = false AND be.assigned_artist_user_id IS NOT NULL
                    GROUP BY 1, 2
                    UNION ALL
                    SELECT b.series_id, br.assigned_artist_user_id, 'Artwork', min(br.created_at)
                    FROM bible_entry_revisions br
                    JOIN bible_entries be ON be.id = br.bible_entry_id
                    JOIN series_bibles b ON b.id = be.series_bible_id
                    WHERE br.is_deleted = false AND br.assigned_artist_user_id IS NOT NULL
                    GROUP BY 1, 2
                ) w
                JOIN series s ON s.id = w.series_id
                JOIN users u ON u.id = w.user_id
                ON CONFLICT (series_id, user_id, work_type) WHERE ended_at IS NULL DO NOTHING;

                -- 3. Người vừa giữ việc sản xuất vừa có dòng Review trong cùng Series: giữ cả hai (đúng lịch sử), không gỡ việc nào.
                --    Họ không nhận thêm Vẽ/Chữ/Dịch lẫn Duyệt cho tới khi Producer xử lý. In ra log migration (db/reports/work_conflicts.sql).
                DO $$
                DECLARE r record;
                BEGIN
                    FOR r IN
                        SELECT p.series_id, p.user_id, string_agg(DISTINCT p.work_type, ',') AS production
                        FROM series_work_slots p
                        WHERE p.work_type IN ('Artwork', 'Lettering', 'Translation')
                          AND EXISTS (SELECT 1 FROM series_work_slots v
                                      WHERE v.series_id = p.series_id AND v.user_id = p.user_id AND v.work_type = 'Review')
                        GROUP BY p.series_id, p.user_id
                    LOOP
                        RAISE WARNING 'WORK_CONFLICT series=% user=% production=% + Review', r.series_id, r.user_id, r.production;
                    END LOOP;
                END $$;

                -- 4. Studio chỉ còn Producer, Publisher, Member (SWS-D1). Chụp vai cũ để Down khôi phục được.
                CREATE TABLE {Backup} (id uuid PRIMARY KEY, role varchar(30) NOT NULL);
                INSERT INTO {Backup} (id, role)
                SELECT id, role FROM workspace_members WHERE role IN ('Writer', 'Artist', 'Letterer', 'Editor');
                UPDATE workspace_members SET role = 'Member' WHERE role IN ('Writer', 'Artist', 'Letterer', 'Editor');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"""
                UPDATE workspace_members wm SET role = b.role FROM {Backup} b WHERE wm.id = b.id;
                DROP TABLE {Backup};
                """);

            migrationBuilder.DropTable(
                name: "series_work_slots");
        }
    }
}

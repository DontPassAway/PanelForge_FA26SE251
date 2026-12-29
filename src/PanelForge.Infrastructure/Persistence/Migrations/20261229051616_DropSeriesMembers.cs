using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DropSeriesMembers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "series_members");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "series_members",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    assigned_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    deleted_by = table.Column<string>(type: "text", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    role = table.Column<string>(type: "varchar(30)", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    updated_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_series_members", x => x.id);
                    table.ForeignKey(
                        name: "FK_series_members_series_series_id",
                        column: x => x.series_id,
                        principalTable: "series",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_series_members_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_series_members_series_user",
                table: "series_members",
                columns: new[] { "series_id", "user_id" },
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "IX_series_members_user_id",
                table: "series_members",
                column: "user_id");

            // Chép ngược từ khe đang mở. series_members chỉ giữ một vai cho mỗi người trong
            // Series, nên ai giữ nhiều khe chỉ còn vai ưu tiên nhất (Duyệt > Kịch bản > Vẽ > Chữ/Dịch):
            // các khe còn lại mất khi Down.
            migrationBuilder.Sql("""
                INSERT INTO series_members (id, series_id, user_id, role, assigned_at, created_at, created_by, is_deleted)
                SELECT DISTINCT ON (s.series_id, s.user_id)
                       gen_random_uuid(), s.series_id, s.user_id,
                       CASE s.work_type WHEN 'Review' THEN 'Editor' WHEN 'Script' THEN 'Writer'
                                        WHEN 'Artwork' THEN 'Artist' ELSE 'Letterer' END,
                       s.started_at, now(), 'migration:DropSeriesMembers.Down', false
                FROM series_work_slots s
                WHERE s.ended_at IS NULL AND s.is_deleted = false
                ORDER BY s.series_id, s.user_id,
                         CASE s.work_type WHEN 'Review' THEN 0 WHEN 'Script' THEN 1 WHEN 'Artwork' THEN 2 ELSE 3 END;
                """);
        }
    }
}

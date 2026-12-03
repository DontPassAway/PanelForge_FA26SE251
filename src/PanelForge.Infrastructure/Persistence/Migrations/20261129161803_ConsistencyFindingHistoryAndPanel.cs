using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ConsistencyFindingHistoryAndPanel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "panel_id",
                table: "consistency_findings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "consistency_findings",
                type: "xid",
                rowVersion: true,
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.CreateTable(
                name: "consistency_finding_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    finding_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_status = table.Column<string>(type: "varchar(30)", nullable: false),
                    to_status = table.Column<string>(type: "varchar(30)", nullable: false),
                    note = table.Column<string>(type: "text", nullable: true),
                    by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_consistency_finding_events", x => x.id);
                    table.ForeignKey(
                        name: "FK_consistency_finding_events_consistency_findings_finding_id",
                        column: x => x.finding_id,
                        principalTable: "consistency_findings",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_consistency_finding_events_finding_at",
                table: "consistency_finding_events",
                columns: new[] { "finding_id", "at" });

            // Finding ảnh cũ lưu Panel vào scene_id: chuyển sang panel_id để scene_id chỉ còn nghĩa là Scene
            migrationBuilder.Sql("""
                UPDATE consistency_findings
                SET panel_id = scene_id, scene_id = NULL
                WHERE rule_code IN ('IMAGE_INCONSISTENCY', 'VISUAL_CHARACTER_DEVIATION') AND scene_id IS NOT NULL;
                """);

            // Giữ quyết định triage đang có vào lịch sử (BR-21): nếu lỗi mở lại, lý do cũ không mất
            migrationBuilder.Sql("""
                INSERT INTO consistency_finding_events (id, finding_id, from_status, to_status, note, by_user_id, at)
                SELECT gen_random_uuid(), id, 'Open', status, triage_note, triaged_by_user_id, triaged_at
                FROM consistency_findings
                WHERE triaged_at IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE consistency_findings
                SET scene_id = panel_id
                WHERE rule_code IN ('IMAGE_INCONSISTENCY', 'VISUAL_CHARACTER_DEVIATION') AND panel_id IS NOT NULL;
                """);

            migrationBuilder.DropTable(
                name: "consistency_finding_events");

            migrationBuilder.DropColumn(
                name: "panel_id",
                table: "consistency_findings");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "consistency_findings");
        }
    }
}

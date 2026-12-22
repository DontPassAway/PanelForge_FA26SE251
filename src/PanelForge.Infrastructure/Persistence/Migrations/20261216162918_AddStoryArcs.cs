using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStoryArcs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "in_story_order",
                table: "chapters",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "story_time_label",
                table: "chapters",
                type: "varchar(100)",
                nullable: true);

            migrationBuilder.AddColumn<uint>(
                name: "xmin",
                table: "chapters",
                type: "xid",
                nullable: false,
                defaultValue: 0u);

            migrationBuilder.CreateTable(
                name: "story_arcs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "varchar(150)", nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    goal = table.Column<string>(type: "varchar(500)", nullable: true),
                    status = table.Column<string>(type: "varchar(20)", nullable: false),
                    reopen_reason = table.Column<string>(type: "varchar(500)", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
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
                    table.PrimaryKey("PK_story_arcs", x => x.id);
                    table.ForeignKey(
                        name: "FK_story_arcs_series_series_id",
                        column: x => x.series_id,
                        principalTable: "series",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "story_arc_chapters",
                columns: table => new
                {
                    arc_id = table.Column<Guid>(type: "uuid", nullable: false),
                    chapter_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_story_arc_chapters", x => new { x.arc_id, x.chapter_id });
                    table.ForeignKey(
                        name: "FK_story_arc_chapters_chapters_chapter_id",
                        column: x => x.chapter_id,
                        principalTable: "chapters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_story_arc_chapters_story_arcs_arc_id",
                        column: x => x.arc_id,
                        principalTable: "story_arcs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_story_arc_chapters_chapter_id",
                table: "story_arc_chapters",
                column: "chapter_id");

            migrationBuilder.CreateIndex(
                name: "ix_story_arcs_series_id",
                table: "story_arcs",
                column: "series_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "story_arc_chapters");

            migrationBuilder.DropTable(
                name: "story_arcs");

            migrationBuilder.DropColumn(
                name: "in_story_order",
                table: "chapters");

            migrationBuilder.DropColumn(
                name: "story_time_label",
                table: "chapters");

            migrationBuilder.DropColumn(
                name: "xmin",
                table: "chapters");
        }
    }
}

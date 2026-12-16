using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlotThreads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "plot_threads",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "varchar(150)", nullable: false),
                    kind = table.Column<string>(type: "varchar(20)", nullable: false),
                    status = table.Column<string>(type: "varchar(20)", nullable: false),
                    opened_in_chapter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    planned_payoff_chapter = table.Column<decimal>(type: "numeric(5,1)", nullable: true),
                    resolved_in_chapter_id = table.Column<Guid>(type: "uuid", nullable: true),
                    resolved_by_beat_id = table.Column<Guid>(type: "uuid", nullable: true),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    abandon_reason = table.Column<string>(type: "varchar(500)", nullable: true),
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
                    table.PrimaryKey("PK_plot_threads", x => x.id);
                    table.ForeignKey(
                        name: "FK_plot_threads_chapters_opened_in_chapter_id",
                        column: x => x.opened_in_chapter_id,
                        principalTable: "chapters",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_plot_threads_chapters_resolved_in_chapter_id",
                        column: x => x.resolved_in_chapter_id,
                        principalTable: "chapters",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_plot_threads_series_series_id",
                        column: x => x.series_id,
                        principalTable: "series",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "plot_thread_beats",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    thread_id = table.Column<Guid>(type: "uuid", nullable: false),
                    chapter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    script_line_id = table.Column<Guid>(type: "uuid", nullable: true),
                    quoted_text = table.Column<string>(type: "varchar(300)", nullable: true),
                    beat_kind = table.Column<string>(type: "varchar(20)", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    retracted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    retracted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    retracted_reason = table.Column<string>(type: "varchar(500)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plot_thread_beats", x => x.id);
                    table.ForeignKey(
                        name: "FK_plot_thread_beats_chapters_chapter_id",
                        column: x => x.chapter_id,
                        principalTable: "chapters",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "FK_plot_thread_beats_plot_threads_thread_id",
                        column: x => x.thread_id,
                        principalTable: "plot_threads",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "plot_thread_entry_links",
                columns: table => new
                {
                    thread_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bible_entry_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plot_thread_entry_links", x => new { x.thread_id, x.bible_entry_id });
                    table.ForeignKey(
                        name: "FK_plot_thread_entry_links_bible_entries_bible_entry_id",
                        column: x => x.bible_entry_id,
                        principalTable: "bible_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_plot_thread_entry_links_plot_threads_thread_id",
                        column: x => x.thread_id,
                        principalTable: "plot_threads",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_plot_thread_beats_chapter_id",
                table: "plot_thread_beats",
                column: "chapter_id");

            migrationBuilder.CreateIndex(
                name: "ix_plot_thread_beats_thread_id",
                table: "plot_thread_beats",
                column: "thread_id");

            migrationBuilder.CreateIndex(
                name: "ix_plot_thread_entry_links_bible_entry_id",
                table: "plot_thread_entry_links",
                column: "bible_entry_id");

            migrationBuilder.CreateIndex(
                name: "IX_plot_threads_opened_in_chapter_id",
                table: "plot_threads",
                column: "opened_in_chapter_id");

            migrationBuilder.CreateIndex(
                name: "IX_plot_threads_resolved_in_chapter_id",
                table: "plot_threads",
                column: "resolved_in_chapter_id");

            migrationBuilder.CreateIndex(
                name: "ix_plot_threads_series_id",
                table: "plot_threads",
                column: "series_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "plot_thread_beats");

            migrationBuilder.DropTable(
                name: "plot_thread_entry_links");

            migrationBuilder.DropTable(
                name: "plot_threads");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddReadershipMetricsAndChapterRatings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "chapter_ratings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    chapter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stars = table.Column<int>(type: "int", nullable: false),
                    language = table.Column<string>(type: "varchar(8)", nullable: false, defaultValue: "vi"),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    updated_by = table.Column<string>(type: "text", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    deleted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    deleted_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_chapter_ratings", x => x.id);
                    table.CheckConstraint("ck_chapter_ratings_stars", "stars BETWEEN 1 AND 5");
                    table.ForeignKey(
                        name: "FK_chapter_ratings_chapters_chapter_id",
                        column: x => x.chapter_id,
                        principalTable: "chapters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_chapter_ratings_series_series_id",
                        column: x => x.series_id,
                        principalTable: "series",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_chapter_ratings_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "chapter_read_sessions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    chapter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_key = table.Column<string>(type: "varchar(64)", nullable: false),
                    viewer_key = table.Column<string>(type: "varchar(80)", nullable: false),
                    language = table.Column<string>(type: "varchar(8)", nullable: false, defaultValue: "vi"),
                    platform = table.Column<string>(type: "varchar(10)", nullable: false, defaultValue: "web"),
                    max_page_index = table.Column<int>(type: "int", nullable: false),
                    dwell_seconds = table.Column<int>(type: "int", nullable: false),
                    completed = table.Column<bool>(type: "boolean", nullable: false),
                    started_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    last_seen_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_chapter_read_sessions", x => x.id);
                    table.CheckConstraint("ck_chapter_read_sessions_dwell", "dwell_seconds >= 0");
                    table.CheckConstraint("ck_chapter_read_sessions_platform", "platform IN ('web','mobile')");
                    table.ForeignKey(
                        name: "FK_chapter_read_sessions_chapters_chapter_id",
                        column: x => x.chapter_id,
                        principalTable: "chapters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_chapter_read_sessions_series_series_id",
                        column: x => x.series_id,
                        principalTable: "series",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "chapter_readership_metrics",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    chapter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    language_code = table.Column<string>(type: "varchar(10)", nullable: false),
                    total_views = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    unique_readers = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    tracked_sessions = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    completed_reads = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    completion_rate = table.Column<decimal>(type: "numeric(5,2)", nullable: false, defaultValue: 0m),
                    avg_reading_time_seconds = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    web_views = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    mobile_views = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    rating_score = table.Column<decimal>(type: "numeric(3,2)", nullable: false, defaultValue: 0m),
                    total_ratings = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    last_synced_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_chapter_readership_metrics", x => x.id);
                    table.ForeignKey(
                        name: "FK_chapter_readership_metrics_chapters_chapter_id",
                        column: x => x.chapter_id,
                        principalTable: "chapters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_chapter_readership_metrics_series_series_id",
                        column: x => x.series_id,
                        principalTable: "series",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_chapter_ratings_chapter_user",
                table: "chapter_ratings",
                columns: new[] { "chapter_id", "user_id" },
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_chapter_ratings_series_id",
                table: "chapter_ratings",
                column: "series_id");

            migrationBuilder.CreateIndex(
                name: "IX_chapter_ratings_user_id",
                table: "chapter_ratings",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_chapter_read_sessions_series_started_at",
                table: "chapter_read_sessions",
                columns: new[] { "series_id", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ux_chapter_read_sessions_chapter_session",
                table: "chapter_read_sessions",
                columns: new[] { "chapter_id", "session_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "idx_readership_series_chapter",
                table: "chapter_readership_metrics",
                columns: new[] { "series_id", "chapter_id" });

            migrationBuilder.CreateIndex(
                name: "uq_chapter_readership",
                table: "chapter_readership_metrics",
                columns: new[] { "chapter_id", "language_code" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "chapter_ratings");

            migrationBuilder.DropTable(
                name: "chapter_read_sessions");

            migrationBuilder.DropTable(
                name: "chapter_readership_metrics");
        }
    }
}

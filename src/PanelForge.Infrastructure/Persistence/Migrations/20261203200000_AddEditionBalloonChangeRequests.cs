using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEditionBalloonChangeRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "edition_balloon_change_requests",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    edition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    chapter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    page_id = table.Column<Guid>(type: "uuid", nullable: false),
                    language_code = table.Column<string>(type: "varchar(10)", nullable: false),
                    element_id = table.Column<Guid>(type: "uuid", nullable: true),
                    source_element_id = table.Column<Guid>(type: "uuid", nullable: true),
                    comment = table.Column<string>(type: "text", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    resolved_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    resolved_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("PK_edition_balloon_change_requests", x => x.id);
                    table.CheckConstraint("ck_edition_balloon_change_requests_one_target", "(element_id IS NULL) <> (source_element_id IS NULL)");
                    table.ForeignKey(
                        name: "FK_edition_balloon_change_requests_chapter_editions_edition_id",
                        column: x => x.edition_id,
                        principalTable: "chapter_editions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_edition_balloon_change_requests_pages_page_id",
                        column: x => x.page_id,
                        principalTable: "pages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_edition_balloon_change_requests_users_requested_by_user_id",
                        column: x => x.requested_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_edition_balloon_change_requests_users_resolved_by_user_id",
                        column: x => x.resolved_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_edition_balloon_change_requests_edition_page",
                table: "edition_balloon_change_requests",
                columns: new[] { "edition_id", "page_id" });

            migrationBuilder.CreateIndex(
                name: "IX_edition_balloon_change_requests_page_id",
                table: "edition_balloon_change_requests",
                column: "page_id");

            migrationBuilder.CreateIndex(
                name: "IX_edition_balloon_change_requests_requested_by_user_id",
                table: "edition_balloon_change_requests",
                column: "requested_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_edition_balloon_change_requests_resolved_by_user_id",
                table: "edition_balloon_change_requests",
                column: "resolved_by_user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "edition_balloon_change_requests");
        }
    }
}

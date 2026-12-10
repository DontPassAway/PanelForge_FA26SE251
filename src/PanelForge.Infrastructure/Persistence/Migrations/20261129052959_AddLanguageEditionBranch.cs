using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLanguageEditionBranch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "assignee_user_id",
                table: "chapter_editions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "base_snapshot_id",
                table: "chapter_editions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_source_outdated",
                table: "chapter_editions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "last_review_comment",
                table: "chapter_editions",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "opened_at",
                table: "chapter_editions",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "opened_by_id",
                table: "chapter_editions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_chapter_editions_assignee_user_id",
                table: "chapter_editions",
                column: "assignee_user_id");

            migrationBuilder.AddForeignKey(
                name: "FK_chapter_editions_users_assignee_user_id",
                table: "chapter_editions",
                column: "assignee_user_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            // BR-34: ấn bản dịch cũ đã nộp/duyệt/phát hành coi như đã mở (giao cho người đã nộp); ấn bản Draft tạo sẵn thì chưa mở
            migrationBuilder.Sql("""
                UPDATE chapter_editions e
                SET opened_at = e.created_at, assignee_user_id = e.translator_user_id
                FROM chapters c JOIN series s ON s.id = c.series_id
                WHERE c.id = e.chapter_id AND e.language_code <> s.original_language
                  AND e.status <> 'Draft' AND e.opened_at IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_chapter_editions_users_assignee_user_id",
                table: "chapter_editions");

            migrationBuilder.DropIndex(
                name: "ix_chapter_editions_assignee_user_id",
                table: "chapter_editions");

            migrationBuilder.DropColumn(
                name: "assignee_user_id",
                table: "chapter_editions");

            migrationBuilder.DropColumn(
                name: "base_snapshot_id",
                table: "chapter_editions");

            migrationBuilder.DropColumn(
                name: "is_source_outdated",
                table: "chapter_editions");

            migrationBuilder.DropColumn(
                name: "last_review_comment",
                table: "chapter_editions");

            migrationBuilder.DropColumn(
                name: "opened_at",
                table: "chapter_editions");

            migrationBuilder.DropColumn(
                name: "opened_by_id",
                table: "chapter_editions");
        }
    }
}

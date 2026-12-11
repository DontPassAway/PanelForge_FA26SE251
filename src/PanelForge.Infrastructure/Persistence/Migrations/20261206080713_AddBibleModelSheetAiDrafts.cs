using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBibleModelSheetAiDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "panel_id",
                table: "ai_image_drafts",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "page_id",
                table: "ai_image_drafts",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "chapter_id",
                table: "ai_image_drafts",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "bible_entry_id",
                table: "ai_image_drafts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "used_bible_revision_id",
                table: "ai_image_drafts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_ai_image_drafts_bible_entry_status",
                table: "ai_image_drafts",
                columns: new[] { "bible_entry_id", "status" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_ai_image_drafts_target",
                table: "ai_image_drafts",
                sql: "(chapter_id IS NOT NULL AND page_id IS NOT NULL AND panel_id IS NOT NULL AND bible_entry_id IS NULL) OR (chapter_id IS NULL AND page_id IS NULL AND panel_id IS NULL AND bible_entry_id IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_ai_image_drafts_bible_entry_status",
                table: "ai_image_drafts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_ai_image_drafts_target",
                table: "ai_image_drafts");

            migrationBuilder.DropColumn(
                name: "bible_entry_id",
                table: "ai_image_drafts");

            migrationBuilder.DropColumn(
                name: "used_bible_revision_id",
                table: "ai_image_drafts");

            migrationBuilder.AlterColumn<Guid>(
                name: "panel_id",
                table: "ai_image_drafts",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "page_id",
                table: "ai_image_drafts",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "chapter_id",
                table: "ai_image_drafts",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}

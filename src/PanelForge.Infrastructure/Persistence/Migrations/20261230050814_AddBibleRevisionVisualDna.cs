using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBibleRevisionVisualDna : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "visual_dna",
                table: "bible_entry_revisions",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "visual_dna_concept_event_id",
                table: "bible_entry_revisions",
                type: "uuid",
                nullable: true);

            // Chỉ rút ảnh nộp từ nay về sau: không để worker tự gọi AI cho toàn bộ thiết kế cũ ngay sau khi nâng cấp.
            // Muốn rút lại một bản cũ: đặt visual_dna_concept_event_id = NULL.
            migrationBuilder.Sql("""
                UPDATE bible_entry_revisions
                SET visual_dna_concept_event_id = current_concept_event_id
                WHERE current_concept_event_id IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "visual_dna",
                table: "bible_entry_revisions");

            migrationBuilder.DropColumn(
                name: "visual_dna_concept_event_id",
                table: "bible_entry_revisions");
        }
    }
}

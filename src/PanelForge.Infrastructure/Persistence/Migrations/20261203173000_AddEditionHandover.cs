using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEditionHandover : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "handed_over_at",
                table: "chapter_editions",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "handed_over_by",
                table: "chapter_editions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "send_back_reason",
                table: "chapter_editions",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "sent_back_at",
                table: "chapter_editions",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "sent_back_by",
                table: "chapter_editions",
                type: "uuid",
                nullable: true);

            // Trước đây bàn giao chương mở phát hành cho mọi ấn bản đã nghiệm thu: giữ nguyên quyền đó cho dữ liệu cũ.
            migrationBuilder.Sql("""
                UPDATE chapter_editions ce
                SET handed_over_at = c.handed_off_at, handed_over_by = c.handed_off_by_id
                FROM chapters c
                WHERE ce.chapter_id = c.id
                  AND c.is_handed_off
                  AND ce.status IN ('Approved', 'Published');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "handed_over_at",
                table: "chapter_editions");

            migrationBuilder.DropColumn(
                name: "handed_over_by",
                table: "chapter_editions");

            migrationBuilder.DropColumn(
                name: "send_back_reason",
                table: "chapter_editions");

            migrationBuilder.DropColumn(
                name: "sent_back_at",
                table: "chapter_editions");

            migrationBuilder.DropColumn(
                name: "sent_back_by",
                table: "chapter_editions");
        }
    }
}

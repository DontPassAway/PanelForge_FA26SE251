using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSnapshotToExportJobsAndPreviewLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "chapter_snapshot_id",
                table: "preview_links",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "chapter_snapshot_id",
                table: "export_jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_preview_links_chapter_snapshot_id",
                table: "preview_links",
                column: "chapter_snapshot_id");

            migrationBuilder.CreateIndex(
                name: "ix_export_jobs_chapter_snapshot_id",
                table: "export_jobs",
                column: "chapter_snapshot_id");

            migrationBuilder.AddForeignKey(
                name: "FK_export_jobs_chapter_snapshots_chapter_snapshot_id",
                table: "export_jobs",
                column: "chapter_snapshot_id",
                principalTable: "chapter_snapshots",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_preview_links_chapter_snapshots_chapter_snapshot_id",
                table: "preview_links",
                column: "chapter_snapshot_id",
                principalTable: "chapter_snapshots",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_export_jobs_chapter_snapshots_chapter_snapshot_id",
                table: "export_jobs");

            migrationBuilder.DropForeignKey(
                name: "FK_preview_links_chapter_snapshots_chapter_snapshot_id",
                table: "preview_links");

            migrationBuilder.DropIndex(
                name: "ix_preview_links_chapter_snapshot_id",
                table: "preview_links");

            migrationBuilder.DropIndex(
                name: "ix_export_jobs_chapter_snapshot_id",
                table: "export_jobs");

            migrationBuilder.DropColumn(
                name: "chapter_snapshot_id",
                table: "preview_links");

            migrationBuilder.DropColumn(
                name: "chapter_snapshot_id",
                table: "export_jobs");
        }
    }
}

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class UniquePageArtworkVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_asset_references_page_stage_version_whole_page",
                table: "asset_references",
                columns: new[] { "page_id", "panel_id", "pipeline_stage_id", "version_number" },
                unique: true,
                filter: "panel_id IS NULL AND created_at >= TIMESTAMPTZ '2026-12-04 00:00:00+00'")
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_asset_references_page_stage_version_whole_page",
                table: "asset_references");
        }
    }
}

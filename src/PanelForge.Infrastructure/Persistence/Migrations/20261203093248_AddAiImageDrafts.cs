using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAiImageDrafts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "source_ai_image_draft_id",
                table: "asset_references",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ai_image_drafts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    chapter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    page_id = table.Column<Guid>(type: "uuid", nullable: false),
                    panel_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_stage_id = table.Column<Guid>(type: "uuid", nullable: true),
                    tool = table.Column<string>(type: "varchar(20)", nullable: false),
                    purpose = table.Column<string>(type: "varchar(20)", nullable: false),
                    background_only = table.Column<bool>(type: "boolean", nullable: false),
                    status = table.Column<string>(type: "varchar(20)", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    instruction = table.Column<string>(type: "varchar(2000)", nullable: true),
                    prompt = table.Column<string>(type: "text", nullable: false),
                    prompt_template = table.Column<string>(type: "varchar(50)", nullable: false),
                    bible_revision_ids_json = table.Column<string>(type: "text", nullable: false),
                    reference_entry_ids_json = table.Column<string>(type: "text", nullable: false),
                    input_asset_reference_id = table.Column<Guid>(type: "uuid", nullable: true),
                    parent_draft_id = table.Column<Guid>(type: "uuid", nullable: true),
                    provider = table.Column<string>(type: "varchar(30)", nullable: false),
                    model = table.Column<string>(type: "varchar(100)", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sha256 = table.Column<string>(type: "varchar(64)", nullable: true),
                    error_code = table.Column<string>(type: "varchar(50)", nullable: true),
                    error_message = table.Column<string>(type: "varchar(1000)", nullable: true),
                    started_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    completed_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    used_asset_reference_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "varchar(100)", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    updated_by = table.Column<string>(type: "varchar(100)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_image_drafts", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ai_image_drafts_panel_status",
                table: "ai_image_drafts",
                columns: new[] { "panel_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_ai_image_drafts_status_created",
                table: "ai_image_drafts",
                columns: new[] { "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_ai_image_drafts_workspace_sha256",
                table: "ai_image_drafts",
                columns: new[] { "workspace_id", "sha256" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_image_drafts");

            migrationBuilder.DropColumn(
                name: "source_ai_image_draft_id",
                table: "asset_references");
        }
    }
}

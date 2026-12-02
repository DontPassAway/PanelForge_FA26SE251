using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSubmittedScriptManifests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "submitted_script_manifests",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    chapter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    script_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    script_content_hash = table.Column<string>(type: "varchar(64)", nullable: false),
                    submitted_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bible_manifest_json = table.Column<string>(type: "jsonb", nullable: false),
                    manifest_hash = table.Column<string>(type: "varchar(64)", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "varchar(100)", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    updated_by = table.Column<string>(type: "varchar(100)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_submitted_script_manifests", x => x.id);
                    table.ForeignKey(
                        name: "FK_submitted_script_manifests_chapters_chapter_id",
                        column: x => x.chapter_id,
                        principalTable: "chapters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_submitted_script_manifests_script_versions_script_version_id",
                        column: x => x.script_version_id,
                        principalTable: "script_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_submitted_script_manifests_chapter_version",
                table: "submitted_script_manifests",
                columns: new[] { "chapter_id", "script_version_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_submitted_script_manifests_script_version_id",
                table: "submitted_script_manifests",
                column: "script_version_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "submitted_script_manifests");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemoveScriptReopenAndImpactFlags : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_chapters_script_versions_previous_frozen_script_version_id",
                table: "chapters");

            migrationBuilder.DropIndex(
                name: "ix_chapters_previous_frozen_script_version_id",
                table: "chapters");

            migrationBuilder.DropColumn(
                name: "has_script_impact",
                table: "stage_progress");

            migrationBuilder.DropColumn(
                name: "impacted_script_line_id",
                table: "stage_progress");

            migrationBuilder.DropColumn(
                name: "previous_frozen_script_version_id",
                table: "chapters");

            migrationBuilder.DropColumn(
                name: "script_reopen_reason",
                table: "chapters");

            migrationBuilder.DropColumn(
                name: "script_reopen_requested_at",
                table: "chapters");

            migrationBuilder.DropColumn(
                name: "script_reopen_requested_by_id",
                table: "chapters");

            migrationBuilder.DropColumn(
                name: "script_reopen_status",
                table: "chapters");

            migrationBuilder.DropColumn(
                name: "has_script_impact",
                table: "assignments");

            migrationBuilder.DropColumn(
                name: "impacted_script_line_id",
                table: "assignments");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "has_script_impact",
                table: "stage_progress",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "impacted_script_line_id",
                table: "stage_progress",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "previous_frozen_script_version_id",
                table: "chapters",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "script_reopen_reason",
                table: "chapters",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "script_reopen_requested_at",
                table: "chapters",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "script_reopen_requested_by_id",
                table: "chapters",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "script_reopen_status",
                table: "chapters",
                type: "varchar(20)",
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<bool>(
                name: "has_script_impact",
                table: "assignments",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "impacted_script_line_id",
                table: "assignments",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_chapters_previous_frozen_script_version_id",
                table: "chapters",
                column: "previous_frozen_script_version_id");

            migrationBuilder.AddForeignKey(
                name: "FK_chapters_script_versions_previous_frozen_script_version_id",
                table: "chapters",
                column: "previous_frozen_script_version_id",
                principalTable: "script_versions",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddScriptCommentVersioning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "previous_resolution",
                table: "script_comments",
                type: "varchar(20)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "previous_resolution_reply",
                table: "script_comments",
                type: "varchar(500)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "previous_resolved_by_id",
                table: "script_comments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "reopen_count",
                table: "script_comments",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "reopen_reason",
                table: "script_comments",
                type: "varchar(500)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "reopened_at",
                table: "script_comments",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "resolved_in_version_id",
                table: "script_comments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "script_version_id",
                table: "script_comments",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<DateTime>(
                name: "unresolved_at_freeze_at",
                table: "script_comments",
                type: "timestamptz",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "previous_resolution",
                table: "script_comments");

            migrationBuilder.DropColumn(
                name: "previous_resolution_reply",
                table: "script_comments");

            migrationBuilder.DropColumn(
                name: "previous_resolved_by_id",
                table: "script_comments");

            migrationBuilder.DropColumn(
                name: "reopen_count",
                table: "script_comments");

            migrationBuilder.DropColumn(
                name: "reopen_reason",
                table: "script_comments");

            migrationBuilder.DropColumn(
                name: "reopened_at",
                table: "script_comments");

            migrationBuilder.DropColumn(
                name: "resolved_in_version_id",
                table: "script_comments");

            migrationBuilder.DropColumn(
                name: "script_version_id",
                table: "script_comments");

            migrationBuilder.DropColumn(
                name: "unresolved_at_freeze_at",
                table: "script_comments");
        }
    }
}

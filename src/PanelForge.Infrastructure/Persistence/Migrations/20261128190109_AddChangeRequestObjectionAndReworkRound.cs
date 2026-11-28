using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddChangeRequestObjectionAndReworkRound : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "rework_round",
                table: "stage_tasks",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "objected_at",
                table: "change_requests",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "objection_reason",
                table: "change_requests",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "rework_round",
                table: "bible_entry_revisions",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "rework_round",
                table: "stage_tasks");

            migrationBuilder.DropColumn(
                name: "objected_at",
                table: "change_requests");

            migrationBuilder.DropColumn(
                name: "objection_reason",
                table: "change_requests");

            migrationBuilder.DropColumn(
                name: "rework_round",
                table: "bible_entry_revisions");
        }
    }
}

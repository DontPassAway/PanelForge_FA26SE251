using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemoveBibleSupersedeAddDefaultStage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_bible_entry_revisions_bible_entry_revisions_supersedes_revi~",
                table: "bible_entry_revisions");

            migrationBuilder.DropIndex(
                name: "ix_bible_entry_revisions_supersedes_revision_id",
                table: "bible_entry_revisions");

            migrationBuilder.DropColumn(
                name: "supersedes_revision_id",
                table: "bible_entry_revisions");

            migrationBuilder.AddColumn<string>(
                name: "default_stage_name",
                table: "bible_entries",
                type: "varchar(100)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "default_stage_name",
                table: "bible_entries");

            migrationBuilder.AddColumn<Guid>(
                name: "supersedes_revision_id",
                table: "bible_entry_revisions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_bible_entry_revisions_supersedes_revision_id",
                table: "bible_entry_revisions",
                column: "supersedes_revision_id");

            migrationBuilder.AddForeignKey(
                name: "FK_bible_entry_revisions_bible_entry_revisions_supersedes_revi~",
                table: "bible_entry_revisions",
                column: "supersedes_revision_id",
                principalTable: "bible_entry_revisions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}

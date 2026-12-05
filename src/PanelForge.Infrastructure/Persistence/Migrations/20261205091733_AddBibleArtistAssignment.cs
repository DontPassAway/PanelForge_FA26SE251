using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBibleArtistAssignment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "assigned_artist_user_id",
                table: "bible_entry_revisions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "assigned_at",
                table: "bible_entry_revisions",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "assigned_by_id",
                table: "bible_entry_revisions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "assignment_due_date",
                table: "bible_entry_revisions",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "assigned_artist_user_id",
                table: "bible_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "assigned_at",
                table: "bible_entries",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "assigned_by_id",
                table: "bible_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "assignment_due_date",
                table: "bible_entries",
                type: "date",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "assigned_artist_user_id",
                table: "bible_entry_revisions");

            migrationBuilder.DropColumn(
                name: "assigned_at",
                table: "bible_entry_revisions");

            migrationBuilder.DropColumn(
                name: "assigned_by_id",
                table: "bible_entry_revisions");

            migrationBuilder.DropColumn(
                name: "assignment_due_date",
                table: "bible_entry_revisions");

            migrationBuilder.DropColumn(
                name: "assigned_artist_user_id",
                table: "bible_entries");

            migrationBuilder.DropColumn(
                name: "assigned_at",
                table: "bible_entries");

            migrationBuilder.DropColumn(
                name: "assigned_by_id",
                table: "bible_entries");

            migrationBuilder.DropColumn(
                name: "assignment_due_date",
                table: "bible_entries");
        }
    }
}

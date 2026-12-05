using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAiReviewMode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ai_marked",
                table: "stage_task_submissions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "ai_reviewed_at",
                table: "stage_task_submissions",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ai_reviewed_by_user_id",
                table: "stage_task_submissions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ai_review_mode",
                table: "series",
                type: "varchar(20)",
                nullable: false,
                defaultValue: "HoldForReview");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ai_marked",
                table: "stage_task_submissions");

            migrationBuilder.DropColumn(
                name: "ai_reviewed_at",
                table: "stage_task_submissions");

            migrationBuilder.DropColumn(
                name: "ai_reviewed_by_user_id",
                table: "stage_task_submissions");

            migrationBuilder.DropColumn(
                name: "ai_review_mode",
                table: "series");
        }
    }
}

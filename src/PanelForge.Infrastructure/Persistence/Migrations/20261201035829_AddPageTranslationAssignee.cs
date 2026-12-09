using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPageTranslationAssignee : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "assignee_user_id",
                table: "page_translation_reviews",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_page_translation_reviews_assignee_user_id",
                table: "page_translation_reviews",
                column: "assignee_user_id");

            migrationBuilder.AddForeignKey(
                name: "FK_page_translation_reviews_users_assignee_user_id",
                table: "page_translation_reviews",
                column: "assignee_user_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_page_translation_reviews_users_assignee_user_id",
                table: "page_translation_reviews");

            migrationBuilder.DropIndex(
                name: "ix_page_translation_reviews_assignee_user_id",
                table: "page_translation_reviews");

            migrationBuilder.DropColumn(
                name: "assignee_user_id",
                table: "page_translation_reviews");
        }
    }
}

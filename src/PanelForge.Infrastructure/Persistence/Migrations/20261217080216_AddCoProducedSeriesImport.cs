using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCoProducedSeriesImport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "studio_series_id",
                table: "series_collaborations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "origin_author_user_id",
                table: "series",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ownership_mode",
                table: "series",
                type: "varchar(20)",
                nullable: false,
                defaultValue: "Studio");

            migrationBuilder.AddColumn<Guid>(
                name: "source_series_id",
                table: "series",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "source_chapter_id",
                table: "chapters",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_series_collaborations_studio_series_id",
                table: "series_collaborations",
                column: "studio_series_id");

            migrationBuilder.CreateIndex(
                name: "IX_series_origin_author_user_id",
                table: "series",
                column: "origin_author_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_series_source_series_id",
                table: "series",
                column: "source_series_id");

            migrationBuilder.CreateIndex(
                name: "ux_chapters_series_source_chapter",
                table: "chapters",
                columns: new[] { "series_id", "source_chapter_id" },
                unique: true,
                filter: "source_chapter_id IS NOT NULL AND is_deleted = false");

            migrationBuilder.AddForeignKey(
                name: "FK_series_series_source_series_id",
                table: "series",
                column: "source_series_id",
                principalTable: "series",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_series_users_origin_author_user_id",
                table: "series",
                column: "origin_author_user_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_series_collaborations_series_studio_series_id",
                table: "series_collaborations",
                column: "studio_series_id",
                principalTable: "series",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_series_series_source_series_id",
                table: "series");

            migrationBuilder.DropForeignKey(
                name: "FK_series_users_origin_author_user_id",
                table: "series");

            migrationBuilder.DropForeignKey(
                name: "FK_series_collaborations_series_studio_series_id",
                table: "series_collaborations");

            migrationBuilder.DropIndex(
                name: "IX_series_collaborations_studio_series_id",
                table: "series_collaborations");

            migrationBuilder.DropIndex(
                name: "IX_series_origin_author_user_id",
                table: "series");

            migrationBuilder.DropIndex(
                name: "ix_series_source_series_id",
                table: "series");

            migrationBuilder.DropIndex(
                name: "ux_chapters_series_source_chapter",
                table: "chapters");

            migrationBuilder.DropColumn(
                name: "studio_series_id",
                table: "series_collaborations");

            migrationBuilder.DropColumn(
                name: "origin_author_user_id",
                table: "series");

            migrationBuilder.DropColumn(
                name: "ownership_mode",
                table: "series");

            migrationBuilder.DropColumn(
                name: "source_series_id",
                table: "series");

            migrationBuilder.DropColumn(
                name: "source_chapter_id",
                table: "chapters");
        }
    }
}

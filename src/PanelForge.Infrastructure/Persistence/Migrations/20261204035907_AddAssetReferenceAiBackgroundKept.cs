using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAssetReferenceAiBackgroundKept : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ai_background_answered_at",
                table: "asset_references",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ai_background_answered_by_user_id",
                table: "asset_references",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ai_background_kept",
                table: "asset_references",
                type: "boolean",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ai_background_answered_at",
                table: "asset_references");

            migrationBuilder.DropColumn(
                name: "ai_background_answered_by_user_id",
                table: "asset_references");

            migrationBuilder.DropColumn(
                name: "ai_background_kept",
                table: "asset_references");
        }
    }
}

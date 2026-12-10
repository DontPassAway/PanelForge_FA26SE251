using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAiImageDailyQuotaAndPreviousPanel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "daily_image_quota",
                table: "workspace_ai_configs",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<DateTime>(
                name: "image_day",
                table: "workspace_ai_configs",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "used_images_today",
                table: "workspace_ai_configs",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<Guid>(
                name: "previous_panel_asset_reference_id",
                table: "ai_image_drafts",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "daily_image_quota",
                table: "workspace_ai_configs");

            migrationBuilder.DropColumn(
                name: "image_day",
                table: "workspace_ai_configs");

            migrationBuilder.DropColumn(
                name: "used_images_today",
                table: "workspace_ai_configs");

            migrationBuilder.DropColumn(
                name: "previous_panel_asset_reference_id",
                table: "ai_image_drafts");
        }
    }
}

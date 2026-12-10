using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAiImageModelPinFallbackSeed : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ai_image_fallback_model",
                table: "series",
                type: "varchar(200)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ai_image_model",
                table: "series",
                type: "varchar(200)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ai_image_provider",
                table: "series",
                type: "varchar(20)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "image_fallback_model",
                table: "ai_provider_credentials",
                type: "varchar(200)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "seed",
                table: "ai_image_drafts",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ai_image_fallback_model",
                table: "series");

            migrationBuilder.DropColumn(
                name: "ai_image_model",
                table: "series");

            migrationBuilder.DropColumn(
                name: "ai_image_provider",
                table: "series");

            migrationBuilder.DropColumn(
                name: "image_fallback_model",
                table: "ai_provider_credentials");

            migrationBuilder.DropColumn(
                name: "seed",
                table: "ai_image_drafts");
        }
    }
}

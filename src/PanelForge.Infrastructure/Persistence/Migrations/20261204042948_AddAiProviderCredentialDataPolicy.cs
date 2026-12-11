using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAiProviderCredentialDataPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "data_use",
                table: "ai_provider_credentials",
                type: "varchar(20)",
                nullable: false,
                defaultValue: "Unknown");

            migrationBuilder.AddColumn<int>(
                name: "log_retention_days",
                table: "ai_provider_credentials",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "data_use",
                table: "ai_provider_credentials");

            migrationBuilder.DropColumn(
                name: "log_retention_days",
                table: "ai_provider_credentials");
        }
    }
}

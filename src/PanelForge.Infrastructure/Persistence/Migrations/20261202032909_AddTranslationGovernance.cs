using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTranslationGovernance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "monthly_translation_character_quota",
                table: "workspace_ai_configs",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "monthly_translation_token_quota",
                table: "workspace_ai_configs",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "series_translation_configs",
                columns: table => new
                {
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    strategy = table.Column<int>(type: "integer", nullable: false),
                    primary_provider = table.Column<int>(type: "integer", nullable: true),
                    fallback_provider = table.Column<int>(type: "integer", nullable: true),
                    auto_fallback = table.Column<bool>(type: "boolean", nullable: false),
                    timeout_seconds = table.Column<int>(type: "integer", nullable: false),
                    retries = table.Column<int>(type: "integer", nullable: false),
                    use_bible_context = table.Column<bool>(type: "boolean", nullable: false),
                    enforce_balloon_fit = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_series_translation_configs", x => x.series_id);
                    table.ForeignKey(
                        name: "FK_series_translation_configs_series_series_id",
                        column: x => x.series_id,
                        principalTable: "series",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "translation_usage_ledger",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt = table.Column<int>(type: "integer", nullable: false),
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    chapter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider = table.Column<int>(type: "integer", nullable: false),
                    meter = table.Column<int>(type: "integer", nullable: false),
                    period_start_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    reserved_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    expires_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    reserved_units = table.Column<long>(type: "bigint", nullable: false),
                    charged_units = table.Column<long>(type: "bigint", nullable: false),
                    characters = table.Column<long>(type: "bigint", nullable: false),
                    tokens = table.Column<long>(type: "bigint", nullable: false),
                    latency_ms = table.Column<int>(type: "integer", nullable: false),
                    completed_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    status = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_translation_usage_ledger", x => new { x.workspace_id, x.request_id, x.attempt });
                    table.ForeignKey(
                        name: "FK_translation_usage_ledger_studio_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalTable: "studio_workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_translation_usage_ledger_workspace_id_period_start_utc_meter",
                table: "translation_usage_ledger",
                columns: new[] { "workspace_id", "period_start_utc", "meter" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "series_translation_configs");

            migrationBuilder.DropTable(
                name: "translation_usage_ledger");

            migrationBuilder.DropColumn(
                name: "monthly_translation_character_quota",
                table: "workspace_ai_configs");

            migrationBuilder.DropColumn(
                name: "monthly_translation_token_quota",
                table: "workspace_ai_configs");
        }
    }
}

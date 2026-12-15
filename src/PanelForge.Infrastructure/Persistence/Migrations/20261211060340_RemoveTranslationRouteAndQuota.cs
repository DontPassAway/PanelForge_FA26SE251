using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemoveTranslationRouteAndQuota : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Plan 28 AIU-12 (Kiên chốt Q1, Q5): bỏ dữ liệu của tuyến Dịch và hạn mức dịch riêng, không chép sang.
            // Enum AiCapability.Translation và QuotaResourceType.Translation* đã xoá: dòng còn giá trị này sẽ làm
            // Enum.Parse lỗi khi đọc, nên phải xoá hoặc đổi trước khi bỏ bảng/cột.
            migrationBuilder.Sql("DELETE FROM ai_routes WHERE capability = 'Translation';");
            migrationBuilder.Sql("UPDATE ai_usage_records SET capability = 'Text' WHERE capability = 'Translation';");
            migrationBuilder.Sql(
                "DELETE FROM quota_increase_requests WHERE resource_type IN ('TranslationCharacters', 'TranslationTokens');");

            migrationBuilder.DropTable(
                name: "translation_usage_ledger");

            migrationBuilder.DropColumn(
                name: "monthly_translation_character_quota",
                table: "workspace_ai_configs");

            migrationBuilder.DropColumn(
                name: "monthly_translation_token_quota",
                table: "workspace_ai_configs");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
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
                name: "translation_usage_ledger",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt = table.Column<int>(type: "integer", nullable: false),
                    chapter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    characters = table.Column<long>(type: "bigint", nullable: false),
                    charged_units = table.Column<long>(type: "bigint", nullable: false),
                    completed_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    credential_id = table.Column<Guid>(type: "uuid", nullable: true),
                    expires_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    is_fallback = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    latency_ms = table.Column<int>(type: "integer", nullable: false),
                    meter = table.Column<int>(type: "integer", nullable: false),
                    period_start_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    provider = table.Column<int>(type: "integer", nullable: false),
                    reserved_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    reserved_units = table.Column<long>(type: "bigint", nullable: false),
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    tokens = table.Column<long>(type: "bigint", nullable: false)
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
    }
}

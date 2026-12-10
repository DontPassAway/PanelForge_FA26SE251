using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Q56 (2026-12-10): mọi Studio và Series chạy một luồng chung (SystemFlowPolicy), nên bỏ hẳn cấu hình tự động theo Studio,
    /// cách dịch, preset chữ và luật nhất quán theo Series. Dữ liệu các bảng này mất hẳn; Down chỉ dựng lại cấu trúc.
    /// </summary>
    public partial class DropPerSeriesFlowSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "consistency_rules");

            migrationBuilder.DropTable(
                name: "series_translation_configs");

            migrationBuilder.DropTable(
                name: "typography_presets");

            migrationBuilder.DropTable(
                name: "workspace_automation_settings");

            migrationBuilder.DropColumn(
                name: "consistency_rule_id",
                table: "consistency_findings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "consistency_rule_id",
                table: "consistency_findings",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "consistency_rules",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    configuration_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    deleted_by = table.Column<string>(type: "text", nullable: true),
                    description = table.Column<string>(type: "text", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    name = table.Column<string>(type: "varchar(200)", nullable: false),
                    pattern = table.Column<string>(type: "text", nullable: true),
                    rule_type = table.Column<string>(type: "varchar(100)", nullable: false),
                    severity = table.Column<string>(type: "varchar(30)", nullable: false, defaultValue: "Warning"),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    updated_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_consistency_rules", x => x.id);
                    table.ForeignKey(
                        name: "FK_consistency_rules_series_series_id",
                        column: x => x.series_id,
                        principalTable: "series",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "series_translation_configs",
                columns: table => new
                {
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    enforce_balloon_fit = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    strategy = table.Column<int>(type: "integer", nullable: false),
                    use_bible_context = table.Column<bool>(type: "boolean", nullable: false)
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
                name: "typography_presets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    deleted_by = table.Column<string>(type: "text", nullable: true),
                    font_family = table.Column<string>(type: "varchar(200)", nullable: false),
                    font_size = table.Column<int>(type: "integer", nullable: false),
                    font_style = table.Column<string>(type: "varchar(50)", nullable: false, defaultValue: "Normal"),
                    font_weight = table.Column<int>(type: "integer", nullable: false, defaultValue: 400),
                    is_default = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    letter_spacing = table.Column<decimal>(type: "numeric(5,2)", nullable: false, defaultValue: 0m),
                    line_height = table.Column<decimal>(type: "numeric(5,2)", nullable: false, defaultValue: 1.2m),
                    name = table.Column<string>(type: "varchar(200)", nullable: false),
                    text_align = table.Column<string>(type: "varchar(30)", nullable: false, defaultValue: "Left"),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    updated_by = table.Column<string>(type: "text", nullable: true),
                    usage_type = table.Column<string>(type: "varchar(50)", nullable: false, defaultValue: "Custom")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_typography_presets", x => x.id);
                    table.ForeignKey(
                        name: "FK_typography_presets_series_series_id",
                        column: x => x.series_id,
                        principalTable: "series",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "workspace_automation_settings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    assign_mode = table.Column<string>(type: "varchar(20)", nullable: false),
                    auto_next_stage = table.Column<bool>(type: "boolean", nullable: false),
                    auto_route_review = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    deleted_by = table.Column<string>(type: "text", nullable: true),
                    escalation_hours = table.Column<int>(type: "integer", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    lead_hours = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    updated_by = table.Column<string>(type: "text", nullable: true),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_workspace_automation_settings", x => x.id);
                    table.ForeignKey(
                        name: "FK_workspace_automation_settings_studio_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalTable: "studio_workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_consistency_rules_series_id",
                table: "consistency_rules",
                column: "series_id");

            migrationBuilder.CreateIndex(
                name: "ix_typography_presets_series_id",
                table: "typography_presets",
                column: "series_id");

            migrationBuilder.CreateIndex(
                name: "ux_workspace_automation_settings_workspace_id",
                table: "workspace_automation_settings",
                column: "workspace_id",
                unique: true,
                filter: "is_deleted = false");
        }
    }
}

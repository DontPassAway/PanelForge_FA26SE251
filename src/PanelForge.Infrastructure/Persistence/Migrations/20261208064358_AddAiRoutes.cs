using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAiRoutes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_workspace_ai_configs_ai_provider_credentials_image_provider~",
                table: "workspace_ai_configs");

            migrationBuilder.DropForeignKey(
                name: "FK_workspace_ai_configs_ai_provider_credentials_provider_crede~",
                table: "workspace_ai_configs");

            migrationBuilder.DropIndex(
                name: "IX_workspace_ai_configs_image_provider_credential_id",
                table: "workspace_ai_configs");

            migrationBuilder.DropIndex(
                name: "IX_workspace_ai_configs_provider_credential_id",
                table: "workspace_ai_configs");

            migrationBuilder.DropIndex(
                name: "ux_ai_provider_credentials_default_image",
                table: "ai_provider_credentials");

            migrationBuilder.DropIndex(
                name: "ux_ai_provider_credentials_default_text",
                table: "ai_provider_credentials");

            // Plan 24 AIP-01: chỉ thêm, không xoá cột. Cột cũ bỏ khỏi model nên bỏ NOT NULL để dòng mới ghi được.
            migrationBuilder.Sql("""
                ALTER TABLE workspace_ai_configs ALTER COLUMN provider DROP NOT NULL;
                ALTER TABLE workspace_ai_configs ALTER COLUMN allowed_models_json DROP NOT NULL;
                ALTER TABLE series_translation_configs ALTER COLUMN auto_fallback DROP NOT NULL;
                ALTER TABLE series_translation_configs ALTER COLUMN retries DROP NOT NULL;
                ALTER TABLE series_translation_configs ALTER COLUMN timeout_seconds DROP NOT NULL;
                ALTER TABLE ai_provider_credentials ALTER COLUMN is_default_image DROP NOT NULL;
                ALTER TABLE ai_provider_credentials ALTER COLUMN is_default_text DROP NOT NULL;
                COMMENT ON COLUMN workspace_ai_configs.provider IS 'Không còn dùng từ plan 24 (ai_routes). Giữ cột, không xoá dữ liệu.';
                COMMENT ON COLUMN workspace_ai_configs.api_key_encrypted IS 'Không còn dùng từ plan 24 (ai_routes). Giữ cột, không xoá dữ liệu.';
                COMMENT ON COLUMN workspace_ai_configs.provider_credential_id IS 'Không còn dùng từ plan 24 (ai_routes). Giữ cột, không xoá dữ liệu.';
                COMMENT ON COLUMN workspace_ai_configs.image_provider_credential_id IS 'Không còn dùng từ plan 24 (ai_routes). Giữ cột, không xoá dữ liệu.';
                COMMENT ON COLUMN workspace_ai_configs.allowed_models_json IS 'Không còn dùng từ plan 24 (ai_routes). Giữ cột, không xoá dữ liệu.';
                COMMENT ON COLUMN series_translation_configs.primary_provider IS 'Không còn dùng từ plan 24 (ai_routes). Giữ cột, không xoá dữ liệu.';
                COMMENT ON COLUMN series_translation_configs.fallback_provider IS 'Không còn dùng từ plan 24 (ai_routes). Giữ cột, không xoá dữ liệu.';
                COMMENT ON COLUMN series_translation_configs.auto_fallback IS 'Không còn dùng từ plan 24 (ai_routes). Giữ cột, không xoá dữ liệu.';
                COMMENT ON COLUMN series_translation_configs.timeout_seconds IS 'Không còn dùng từ plan 24 (ai_routes). Giữ cột, không xoá dữ liệu.';
                COMMENT ON COLUMN series_translation_configs.retries IS 'Không còn dùng từ plan 24 (ai_routes). Giữ cột, không xoá dữ liệu.';
                COMMENT ON COLUMN ai_provider_credentials.is_default_text IS 'Không còn dùng từ plan 24 (ai_routes). Giữ cột, không xoá dữ liệu.';
                COMMENT ON COLUMN ai_provider_credentials.is_default_image IS 'Không còn dùng từ plan 24 (ai_routes). Giữ cột, không xoá dữ liệu.';
                """);

            migrationBuilder.AddColumn<Guid>(
                name: "credential_id",
                table: "translation_usage_ledger",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_fallback",
                table: "translation_usage_ledger",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "capability",
                table: "ai_usage_records",
                type: "varchar(20)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "credential_id",
                table: "ai_usage_records",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_fallback",
                table: "ai_usage_records",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ai_routes",
                columns: table => new
                {
                    capability = table.Column<string>(type: "varchar(20)", nullable: false),
                    primary_credential_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fallback_credential_id = table.Column<Guid>(type: "uuid", nullable: true),
                    changed_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_routes", x => x.capability);
                    table.ForeignKey(
                        name: "FK_ai_routes_ai_provider_credentials_fallback_credential_id",
                        column: x => x.fallback_credential_id,
                        principalTable: "ai_provider_credentials",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ai_routes_ai_provider_credentials_primary_credential_id",
                        column: x => x.primary_credential_id,
                        principalTable: "ai_provider_credentials",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ai_usage_records_fallback",
                table: "ai_usage_records",
                columns: new[] { "capability", "occurred_at_utc" },
                filter: "is_fallback");

            migrationBuilder.CreateIndex(
                name: "IX_ai_routes_fallback_credential_id",
                table: "ai_routes",
                column: "fallback_credential_id");

            migrationBuilder.CreateIndex(
                name: "IX_ai_routes_primary_credential_id",
                table: "ai_routes",
                column: "primary_credential_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_routes");

            migrationBuilder.DropIndex(
                name: "ix_ai_usage_records_fallback",
                table: "ai_usage_records");

            migrationBuilder.DropColumn(
                name: "credential_id",
                table: "translation_usage_ledger");

            migrationBuilder.DropColumn(
                name: "is_fallback",
                table: "translation_usage_ledger");

            migrationBuilder.DropColumn(
                name: "capability",
                table: "ai_usage_records");

            migrationBuilder.DropColumn(
                name: "credential_id",
                table: "ai_usage_records");

            migrationBuilder.DropColumn(
                name: "is_fallback",
                table: "ai_usage_records");

            migrationBuilder.Sql("""
                UPDATE workspace_ai_configs SET provider = '' WHERE provider IS NULL;
                ALTER TABLE workspace_ai_configs ALTER COLUMN provider SET NOT NULL;
                UPDATE workspace_ai_configs SET allowed_models_json = '[]'::jsonb WHERE allowed_models_json IS NULL;
                ALTER TABLE workspace_ai_configs ALTER COLUMN allowed_models_json SET NOT NULL;
                UPDATE series_translation_configs SET auto_fallback = false WHERE auto_fallback IS NULL;
                ALTER TABLE series_translation_configs ALTER COLUMN auto_fallback SET NOT NULL;
                UPDATE series_translation_configs SET retries = 0 WHERE retries IS NULL;
                ALTER TABLE series_translation_configs ALTER COLUMN retries SET NOT NULL;
                UPDATE series_translation_configs SET timeout_seconds = 0 WHERE timeout_seconds IS NULL;
                ALTER TABLE series_translation_configs ALTER COLUMN timeout_seconds SET NOT NULL;
                UPDATE ai_provider_credentials SET is_default_image = false WHERE is_default_image IS NULL;
                ALTER TABLE ai_provider_credentials ALTER COLUMN is_default_image SET NOT NULL;
                UPDATE ai_provider_credentials SET is_default_text = false WHERE is_default_text IS NULL;
                ALTER TABLE ai_provider_credentials ALTER COLUMN is_default_text SET NOT NULL;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_workspace_ai_configs_image_provider_credential_id",
                table: "workspace_ai_configs",
                column: "image_provider_credential_id");

            migrationBuilder.CreateIndex(
                name: "IX_workspace_ai_configs_provider_credential_id",
                table: "workspace_ai_configs",
                column: "provider_credential_id");

            migrationBuilder.CreateIndex(
                name: "ux_ai_provider_credentials_default_image",
                table: "ai_provider_credentials",
                column: "is_default_image",
                unique: true,
                filter: "is_default_image AND NOT is_deleted");

            migrationBuilder.CreateIndex(
                name: "ux_ai_provider_credentials_default_text",
                table: "ai_provider_credentials",
                column: "is_default_text",
                unique: true,
                filter: "is_default_text AND NOT is_deleted");

            migrationBuilder.AddForeignKey(
                name: "FK_workspace_ai_configs_ai_provider_credentials_image_provider~",
                table: "workspace_ai_configs",
                column: "image_provider_credential_id",
                principalTable: "ai_provider_credentials",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_workspace_ai_configs_ai_provider_credentials_provider_crede~",
                table: "workspace_ai_configs",
                column: "provider_credential_id",
                principalTable: "ai_provider_credentials",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}

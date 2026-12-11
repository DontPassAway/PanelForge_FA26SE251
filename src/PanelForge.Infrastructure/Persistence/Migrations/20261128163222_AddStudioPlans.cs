using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStudioPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "studio_plan_id",
                table: "payment_transactions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "studio_plans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "varchar(80)", nullable: false),
                    description = table.Column<string>(type: "varchar(500)", nullable: true),
                    price_vnd = table.Column<int>(type: "integer", nullable: false),
                    storage_bytes = table.Column<long>(type: "bigint", nullable: false),
                    ai_tokens = table.Column<long>(type: "bigint", nullable: false),
                    is_highlighted = table.Column<bool>(type: "boolean", nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    changed_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    updated_by = table.Column<string>(type: "text", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    deleted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    deleted_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_studio_plans", x => x.id);
                    table.CheckConstraint("ck_studio_plans_price_positive", "price_vnd > 0");
                    table.CheckConstraint("ck_studio_plans_resources_non_negative", "storage_bytes >= 0 AND ai_tokens >= 0");
                    table.ForeignKey(
                        name: "FK_studio_plans_users_changed_by_user_id",
                        column: x => x.changed_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_payment_transactions_studio_plan_id",
                table: "payment_transactions",
                column: "studio_plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_studio_plans_active_sort",
                table: "studio_plans",
                columns: new[] { "is_active", "sort_order" });

            migrationBuilder.CreateIndex(
                name: "IX_studio_plans_changed_by_user_id",
                table: "studio_plans",
                column: "changed_by_user_id");

            // D13: giá gói duy nhất đang bán (D11) thành gói đầu tiên của danh mục, kèm tài nguyên mặc định đang áp dụng
            // (chính sách hạn mức mới nhất, chưa có thì 5 GB / 1 triệu token như WorkspaceDefaults), để Studio đang bán không bị ngắt.
            migrationBuilder.Sql("""
                INSERT INTO studio_plans (id, name, description, price_vnd, storage_bytes, ai_tokens, is_highlighted,
                                          sort_order, is_active, changed_by_user_id, created_at, is_deleted)
                SELECT gen_random_uuid(), 'Gói Khởi đầu', 'Mở Studio và nhận tài nguyên cho một Studio.', p.price_vnd,
                       COALESCE((SELECT q.storage_quota_bytes FROM quota_policies q ORDER BY q.created_at DESC LIMIT 1), 5368709120),
                       COALESCE((SELECT q.monthly_token_quota FROM quota_policies q ORDER BY q.created_at DESC LIMIT 1), 1000000),
                       FALSE, 1, TRUE, p.changed_by_user_id, now(), FALSE
                FROM studio_package_prices p
                WHERE NOT p.is_deleted
                ORDER BY p.created_at DESC
                LIMIT 1;
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_payment_transactions_studio_plans_studio_plan_id",
                table: "payment_transactions",
                column: "studio_plan_id",
                principalTable: "studio_plans",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_payment_transactions_studio_plans_studio_plan_id",
                table: "payment_transactions");

            migrationBuilder.DropTable(
                name: "studio_plans");

            migrationBuilder.DropIndex(
                name: "ix_payment_transactions_studio_plan_id",
                table: "payment_transactions");

            migrationBuilder.DropColumn(
                name: "studio_plan_id",
                table: "payment_transactions");
        }
    }
}

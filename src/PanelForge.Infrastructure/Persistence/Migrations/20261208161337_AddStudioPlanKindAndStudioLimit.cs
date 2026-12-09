using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStudioPlanKindAndStudioLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_studio_plans_price_positive",
                table: "studio_plans");

            migrationBuilder.AddColumn<int>(
                name: "max_studios",
                table: "studio_resource_pools",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "kind",
                table: "studio_plans",
                type: "varchar(20)",
                nullable: false,
                defaultValue: "OpenStudio");

            migrationBuilder.AddColumn<int>(
                name: "max_studios",
                table: "studio_plans",
                type: "integer",
                nullable: true);

            // Gói có trước OPS-43 đều là gói mở Studio; cho 1 Studio để Admin tự chỉnh hoặc ẩn.
            // Kho của người đã mua trước đó giữ max_studios null (không giới hạn).
            migrationBuilder.Sql("UPDATE studio_plans SET max_studios = 1 WHERE kind = 'OpenStudio' AND max_studios IS NULL;");

            migrationBuilder.AddCheckConstraint(
                name: "ck_studio_plans_max_studios",
                table: "studio_plans",
                sql: "(kind = 'OpenStudio' AND max_studios BETWEEN 1 AND 100) OR (kind = 'TopUp' AND max_studios IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_studio_plans_price_valid",
                table: "studio_plans",
                sql: "price_vnd > 0 OR (price_vnd = 0 AND kind = 'OpenStudio')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_studio_plans_max_studios",
                table: "studio_plans");

            migrationBuilder.DropCheckConstraint(
                name: "ck_studio_plans_price_valid",
                table: "studio_plans");

            migrationBuilder.DropColumn(
                name: "max_studios",
                table: "studio_resource_pools");

            migrationBuilder.DropColumn(
                name: "kind",
                table: "studio_plans");

            migrationBuilder.DropColumn(
                name: "max_studios",
                table: "studio_plans");

            migrationBuilder.AddCheckConstraint(
                name: "ck_studio_plans_price_positive",
                table: "studio_plans",
                sql: "price_vnd > 0");
        }
    }
}

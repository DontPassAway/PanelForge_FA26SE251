using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSeriesSchedulePolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "reviewer_lock_policy",
                table: "series",
                type: "varchar(24)",
                nullable: false,
                defaultValue: "SeriesScoped");

            migrationBuilder.AddColumn<string>(
                name: "sla_preset",
                table: "series",
                type: "varchar(16)",
                nullable: false,
                defaultValue: "Monthly");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "reviewer_lock_policy",
                table: "series");

            migrationBuilder.DropColumn(
                name: "sla_preset",
                table: "series");
        }
    }
}

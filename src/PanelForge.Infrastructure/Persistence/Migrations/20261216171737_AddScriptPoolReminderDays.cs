using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddScriptPoolReminderDays : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "script_pool_reminder_days",
                table: "series",
                type: "integer",
                nullable: false,
                defaultValue: 7); // MK-3: Series có sẵn nhắc sau 7 ngày như Series mới
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "script_pool_reminder_days",
                table: "series");
        }
    }
}

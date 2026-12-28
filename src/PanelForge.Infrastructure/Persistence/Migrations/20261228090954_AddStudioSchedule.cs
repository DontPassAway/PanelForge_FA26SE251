using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStudioSchedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "digest_hour",
                table: "studio_workspaces",
                type: "integer",
                nullable: false,
                defaultValue: 8);

            migrationBuilder.AddColumn<bool>(
                name: "skip_weekends",
                table: "studio_workspaces",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "time_zone",
                table: "studio_workspaces",
                type: "varchar(64)",
                nullable: false,
                defaultValue: "Asia/Ho_Chi_Minh");

            migrationBuilder.CreateTable(
                name: "attention_digest_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "varchar(40)", nullable: false),
                    title = table.Column<string>(type: "varchar(200)", nullable: false),
                    message = table.Column<string>(type: "text", nullable: false),
                    chapter_id = table.Column<Guid>(type: "uuid", nullable: true),
                    series_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    sent_at = table.Column<DateTime>(type: "timestamptz", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_attention_digest_entries", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "studio_holidays",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    name = table.Column<string>(type: "varchar(200)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_studio_holidays", x => x.id);
                    table.ForeignKey(
                        name: "FK_studio_holidays_studio_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalTable: "studio_workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_attention_digest_entries_user_sent",
                table: "attention_digest_entries",
                columns: new[] { "user_id", "sent_at" });

            migrationBuilder.CreateIndex(
                name: "ux_studio_holidays_workspace_date",
                table: "studio_holidays",
                columns: new[] { "workspace_id", "date" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "attention_digest_entries");

            migrationBuilder.DropTable(
                name: "studio_holidays");

            migrationBuilder.DropColumn(
                name: "digest_hour",
                table: "studio_workspaces");

            migrationBuilder.DropColumn(
                name: "skip_weekends",
                table: "studio_workspaces");

            migrationBuilder.DropColumn(
                name: "time_zone",
                table: "studio_workspaces");
        }
    }
}

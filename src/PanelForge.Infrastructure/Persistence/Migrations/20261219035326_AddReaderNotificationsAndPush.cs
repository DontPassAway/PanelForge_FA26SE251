using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddReaderNotificationsAndPush : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "amount_vnd",
                table: "notifications",
                type: "numeric(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "language",
                table: "notifications",
                type: "varchar(8)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "order_code",
                table: "notifications",
                type: "varchar(64)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "push_handled_at",
                table: "notifications",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "push_devices",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token = table.Column<string>(type: "varchar(512)", nullable: false),
                    platform = table.Column<string>(type: "varchar(16)", nullable: false),
                    last_seen_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    updated_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_push_devices", x => x.id);
                    table.ForeignKey(
                        name: "FK_push_devices_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "reader_notification_preferences",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    new_episodes = table.Column<bool>(type: "boolean", nullable: false),
                    wallet_transactions = table.Column<bool>(type: "boolean", nullable: false),
                    system = table.Column<bool>(type: "boolean", nullable: false),
                    quiet_start_minute = table.Column<int>(type: "int", nullable: true),
                    quiet_end_minute = table.Column<int>(type: "int", nullable: true),
                    time_zone = table.Column<string>(type: "varchar(64)", nullable: false),
                    muted_series_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    updated_by = table.Column<string>(type: "text", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    deleted_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reader_notification_preferences", x => x.id);
                    table.ForeignKey(
                        name: "FK_reader_notification_preferences_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_notifications_push_pending",
                table: "notifications",
                column: "created_at",
                filter: "push_handled_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_notifications_user_chapter_type",
                table: "notifications",
                columns: new[] { "user_id", "chapter_id", "type" });

            migrationBuilder.CreateIndex(
                name: "ix_chapter_views_viewed_at_chapter",
                table: "chapter_views",
                columns: new[] { "viewed_at", "chapter_id" });

            migrationBuilder.CreateIndex(
                name: "ix_push_devices_token",
                table: "push_devices",
                column: "token",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_push_devices_user",
                table: "push_devices",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_reader_notification_preferences_user",
                table: "reader_notification_preferences",
                column: "user_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "push_devices");

            migrationBuilder.DropTable(
                name: "reader_notification_preferences");

            migrationBuilder.DropIndex(
                name: "ix_notifications_push_pending",
                table: "notifications");

            migrationBuilder.DropIndex(
                name: "ix_notifications_user_chapter_type",
                table: "notifications");

            migrationBuilder.DropIndex(
                name: "ix_chapter_views_viewed_at_chapter",
                table: "chapter_views");

            migrationBuilder.DropColumn(
                name: "amount_vnd",
                table: "notifications");

            migrationBuilder.DropColumn(
                name: "language",
                table: "notifications");

            migrationBuilder.DropColumn(
                name: "order_code",
                table: "notifications");

            migrationBuilder.DropColumn(
                name: "push_handled_at",
                table: "notifications");
        }
    }
}

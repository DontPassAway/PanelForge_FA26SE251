using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAccountSecurity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "last_password_changed_at",
                table: "users",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_audit_logs_user_id_action_timestamp_utc",
                table: "audit_logs",
                columns: new[] { "user_id", "action", "timestamp_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_audit_logs_user_id_action_timestamp_utc",
                table: "audit_logs");

            migrationBuilder.DropColumn(
                name: "last_password_changed_at",
                table: "users");
        }
    }
}

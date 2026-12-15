using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAdminPaymentExceptionTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "payment_exceptions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_code = table.Column<string>(type: "varchar(64)", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    amount_vnd = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                    reason = table.Column<string>(type: "varchar(30)", nullable: false),
                    provider_reference = table.Column<string>(type: "varchar(128)", nullable: false),
                    bank_reference_code = table.Column<string>(type: "varchar(64)", nullable: true),
                    bank_account_no = table.Column<string>(type: "varchar(50)", nullable: true),
                    details = table.Column<string>(type: "text", nullable: true),
                    status = table.Column<string>(type: "varchar(20)", nullable: false),
                    resolved_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    resolved_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    resolution_note = table.Column<string>(type: "text", nullable: true),
                    refund_order_code = table.Column<string>(type: "varchar(64)", nullable: true),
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
                    table.PrimaryKey("PK_payment_exceptions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sepay_reconciliation_days",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    system_total_vnd = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                    sepay_total_vnd = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                    difference_vnd = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                    status = table.Column<string>(type: "varchar(20)", nullable: false),
                    error_message = table.Column<string>(type: "text", nullable: true),
                    discrepancies_json = table.Column<string>(type: "jsonb", nullable: false),
                    checked_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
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
                    table.PrimaryKey("PK_sepay_reconciliation_days", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "storage_usage_snapshots",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    measured_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    total_bytes = table.Column<long>(type: "bigint", nullable: false),
                    object_count = table.Column<int>(type: "integer", nullable: false),
                    orphan_bytes = table.Column<long>(type: "bigint", nullable: false),
                    unattributed_bytes = table.Column<long>(type: "bigint", nullable: false),
                    workspace_breakdown_json = table.Column<string>(type: "jsonb", nullable: false),
                    last_error = table.Column<string>(type: "text", nullable: true),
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
                    table.PrimaryKey("PK_storage_usage_snapshots", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_payment_exceptions_provider_reference",
                table: "payment_exceptions",
                column: "provider_reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_payment_exceptions_status_created_at",
                table: "payment_exceptions",
                columns: new[] { "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_sepay_reconciliation_days_date",
                table: "sepay_reconciliation_days",
                column: "date",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_storage_usage_snapshots_measured_at_utc",
                table: "storage_usage_snapshots",
                column: "measured_at_utc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "payment_exceptions");

            migrationBuilder.DropTable(
                name: "sepay_reconciliation_days");

            migrationBuilder.DropTable(
                name: "storage_usage_snapshots");
        }
    }
}

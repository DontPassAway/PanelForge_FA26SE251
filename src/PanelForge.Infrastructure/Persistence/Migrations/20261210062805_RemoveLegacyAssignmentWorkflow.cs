using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemoveLegacyAssignmentWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Bỏ hẳn luồng giao việc V2: yêu cầu sửa gắn việc V2 (không có ô lưới) không còn chỗ nào đọc được.
            migrationBuilder.Sql("DELETE FROM change_requests WHERE stage_task_id IS NULL;");

            migrationBuilder.DropForeignKey(
                name: "FK_change_requests_assignments_assignment_id",
                table: "change_requests");

            migrationBuilder.DropForeignKey(
                name: "FK_change_requests_submissions_submission_id",
                table: "change_requests");

            migrationBuilder.DropTable(
                name: "stage_progress");

            migrationBuilder.DropTable(
                name: "submissions");

            migrationBuilder.DropTable(
                name: "assignments");

            migrationBuilder.DropIndex(
                name: "ix_change_requests_assignment_id",
                table: "change_requests");

            migrationBuilder.DropIndex(
                name: "ix_change_requests_submission_id",
                table: "change_requests");

            migrationBuilder.DropCheckConstraint(
                name: "ck_change_requests_one_work_item",
                table: "change_requests");

            migrationBuilder.DropColumn(
                name: "assignment_id",
                table: "change_requests");

            migrationBuilder.DropColumn(
                name: "submission_id",
                table: "change_requests");

            migrationBuilder.AddCheckConstraint(
                name: "ck_change_requests_stage_task",
                table: "change_requests",
                sql: "stage_task_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_change_requests_stage_task",
                table: "change_requests");

            migrationBuilder.AddColumn<Guid>(
                name: "assignment_id",
                table: "change_requests",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "submission_id",
                table: "change_requests",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "assignments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    assignee_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    chapter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_stage_id = table.Column<Guid>(type: "uuid", nullable: false),
                    series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    assigned_role = table.Column<string>(type: "varchar(30)", nullable: false),
                    batch_id = table.Column<Guid>(type: "uuid", nullable: true),
                    brief = table.Column<string>(type: "text", nullable: false),
                    cancel_reason = table.Column<string>(type: "text", nullable: true),
                    completed_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    deleted_by = table.Column<string>(type: "text", nullable: true),
                    depends_on_assignment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    depends_on_assignment_ids_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb"),
                    due_date = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    entity_type = table.Column<string>(type: "varchar(20)", nullable: false),
                    impact_review_reason = table.Column<string>(type: "text", nullable: true),
                    impact_review_requested_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    last_feedback_comment = table.Column<string>(type: "text", nullable: true),
                    priority = table.Column<string>(type: "varchar(20)", nullable: false),
                    reference_asset_urls_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb"),
                    reference_notes = table.Column<string>(type: "text", nullable: true),
                    started_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    status = table.Column<string>(type: "varchar(30)", nullable: false),
                    target_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    updated_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_assignments", x => x.id);
                    table.ForeignKey(
                        name: "FK_assignments_assignments_depends_on_assignment_id",
                        column: x => x.depends_on_assignment_id,
                        principalTable: "assignments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_assignments_chapters_chapter_id",
                        column: x => x.chapter_id,
                        principalTable: "chapters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_assignments_pipeline_stages_pipeline_stage_id",
                        column: x => x.pipeline_stage_id,
                        principalTable: "pipeline_stages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_assignments_series_series_id",
                        column: x => x.series_id,
                        principalTable: "series",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_assignments_users_assignee_user_id",
                        column: x => x.assignee_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "stage_progress",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    deleted_by = table.Column<string>(type: "text", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    panel_id = table.Column<Guid>(type: "uuid", nullable: true),
                    pipeline_stage_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "varchar(30)", nullable: false),
                    submitted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    submitted_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    updated_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stage_progress", x => x.id);
                    table.ForeignKey(
                        name: "FK_stage_progress_panels_panel_id",
                        column: x => x.panel_id,
                        principalTable: "panels",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_stage_progress_pipeline_stages_pipeline_stage_id",
                        column: x => x.pipeline_stage_id,
                        principalTable: "pipeline_stages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "submissions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    artwork_reference_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    assignment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_number = table.Column<int>(type: "int", nullable: false),
                    canvas_versions_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    chapter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    chapter_version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_by = table.Column<string>(type: "text", nullable: true),
                    decided_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decision_comment = table.Column<string>(type: "text", nullable: true),
                    deleted_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    deleted_by = table.Column<string>(type: "text", nullable: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    panel_layout_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb"),
                    script_revision_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false, defaultValueSql: "'{}'::uuid[]"),
                    status = table.Column<string>(type: "varchar(30)", nullable: false),
                    submitted_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    submitted_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    updated_by = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_submissions", x => x.id);
                    table.ForeignKey(
                        name: "FK_submissions_assignments_assignment_id",
                        column: x => x.assignment_id,
                        principalTable: "assignments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_change_requests_assignment_id",
                table: "change_requests",
                column: "assignment_id");

            migrationBuilder.CreateIndex(
                name: "ix_change_requests_submission_id",
                table: "change_requests",
                column: "submission_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_change_requests_one_work_item",
                table: "change_requests",
                sql: "num_nonnulls(assignment_id, stage_task_id) = 1");

            migrationBuilder.CreateIndex(
                name: "ix_assignments_assignee_user_id",
                table: "assignments",
                column: "assignee_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_assignments_batch_id",
                table: "assignments",
                column: "batch_id");

            migrationBuilder.CreateIndex(
                name: "ix_assignments_chapter_id",
                table: "assignments",
                column: "chapter_id");

            migrationBuilder.CreateIndex(
                name: "ix_assignments_depends_on_assignment_id",
                table: "assignments",
                column: "depends_on_assignment_id");

            migrationBuilder.CreateIndex(
                name: "ix_assignments_due_date",
                table: "assignments",
                column: "due_date");

            migrationBuilder.CreateIndex(
                name: "ix_assignments_pipeline_stage_id",
                table: "assignments",
                column: "pipeline_stage_id");

            migrationBuilder.CreateIndex(
                name: "ix_assignments_series_id",
                table: "assignments",
                column: "series_id");

            migrationBuilder.CreateIndex(
                name: "ix_assignments_status",
                table: "assignments",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ix_assignments_target_entity_id",
                table: "assignments",
                column: "target_entity_id");

            migrationBuilder.CreateIndex(
                name: "uq_active_assignment",
                table: "assignments",
                columns: new[] { "pipeline_stage_id", "target_entity_id", "entity_type" },
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_stage_progress_panel_stage",
                table: "stage_progress",
                columns: new[] { "panel_id", "pipeline_stage_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_stage_progress_pipeline_stage_id",
                table: "stage_progress",
                column: "pipeline_stage_id");

            migrationBuilder.CreateIndex(
                name: "ix_submissions_assignment_attempt",
                table: "submissions",
                columns: new[] { "assignment_id", "attempt_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_submissions_chapter_id",
                table: "submissions",
                column: "chapter_id");

            migrationBuilder.AddForeignKey(
                name: "FK_change_requests_assignments_assignment_id",
                table: "change_requests",
                column: "assignment_id",
                principalTable: "assignments",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_change_requests_submissions_submission_id",
                table: "change_requests",
                column: "submission_id",
                principalTable: "submissions",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPersonalWorkspaceAndSeriesCollaboration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "kind",
                table: "studio_workspaces",
                type: "varchar(20)",
                nullable: false,
                defaultValue: "Studio");

            migrationBuilder.CreateTable(
                name: "series_collaborations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_series_id = table.Column<Guid>(type: "uuid", nullable: false),
                    studio_workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    proposed_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "varchar(20)", nullable: false),
                    message = table.Column<string>(type: "varchar(2000)", nullable: true),
                    terms_accepted_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    decline_reason = table.Column<string>(type: "varchar(1000)", nullable: true),
                    responded_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    responded_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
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
                    table.PrimaryKey("PK_series_collaborations", x => x.id);
                    table.ForeignKey(
                        name: "FK_series_collaborations_series_source_series_id",
                        column: x => x.source_series_id,
                        principalTable: "series",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_series_collaborations_studio_workspaces_studio_workspace_id",
                        column: x => x.studio_workspace_id,
                        principalTable: "studio_workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "series_collaboration_samples",
                columns: table => new
                {
                    chapter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    collaboration_id = table.Column<Guid>(type: "uuid", nullable: false),
                    script_version_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_series_collaboration_samples", x => new { x.collaboration_id, x.chapter_id });
                    table.ForeignKey(
                        name: "FK_series_collaboration_samples_series_collaborations_collabor~",
                        column: x => x.collaboration_id,
                        principalTable: "series_collaborations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ux_studio_workspaces_personal_owner",
                table: "studio_workspaces",
                column: "owner_id",
                unique: true,
                filter: "kind = 'Personal' AND is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_series_collaborations_proposed_by_user_id",
                table: "series_collaborations",
                column: "proposed_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_series_collaborations_studio_workspace_id",
                table: "series_collaborations",
                column: "studio_workspace_id");

            migrationBuilder.CreateIndex(
                name: "ux_series_collaborations_source_open",
                table: "series_collaborations",
                column: "source_series_id",
                unique: true,
                filter: "status IN ('Pending', 'Active') AND is_deleted = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "series_collaboration_samples");

            migrationBuilder.DropTable(
                name: "series_collaborations");

            migrationBuilder.DropIndex(
                name: "ux_studio_workspaces_personal_owner",
                table: "studio_workspaces");

            migrationBuilder.DropColumn(
                name: "kind",
                table: "studio_workspaces");
        }
    }
}

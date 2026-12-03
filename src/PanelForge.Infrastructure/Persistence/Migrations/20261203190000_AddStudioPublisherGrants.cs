using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStudioPublisherGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_users_single_active_publisher",
                table: "users");

            migrationBuilder.CreateTable(
                name: "studio_publisher_grants",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    publisher_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    granted_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    granted_at = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    revoked_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    revoked_at = table.Column<DateTime>(type: "timestamptz", nullable: true),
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
                    table.PrimaryKey("PK_studio_publisher_grants", x => x.id);
                    table.ForeignKey(
                        name: "FK_studio_publisher_grants_studio_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalTable: "studio_workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_studio_publisher_grants_users_granted_by_user_id",
                        column: x => x.granted_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_studio_publisher_grants_users_publisher_user_id",
                        column: x => x.publisher_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_studio_publisher_grants_users_revoked_by_user_id",
                        column: x => x.revoked_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_studio_publisher_grants_granted_by_user_id",
                table: "studio_publisher_grants",
                column: "granted_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_studio_publisher_grants_publisher",
                table: "studio_publisher_grants",
                column: "publisher_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_studio_publisher_grants_revoked_by_user_id",
                table: "studio_publisher_grants",
                column: "revoked_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ux_studio_publisher_grants_active",
                table: "studio_publisher_grants",
                columns: new[] { "workspace_id", "publisher_user_id" },
                unique: true,
                filter: "revoked_at IS NULL AND is_deleted = false");

            // IMP-0.4: giữ nguyên quyền hiện có. Mọi Publisher đang tồn tại được cấp quyền trên mọi Studio đang có,
            // người cấp ghi là Owner của Studio. Studio tạo sau migration phải tự cấp.
            migrationBuilder.Sql("""
                INSERT INTO studio_publisher_grants
                    (id, workspace_id, publisher_user_id, granted_by_user_id, granted_at, created_at, is_deleted)
                SELECT gen_random_uuid(), w.id, u.id, w.owner_id, now(), now(), false
                FROM studio_workspaces w
                CROSS JOIN users u
                WHERE w.is_deleted = false
                  AND u.role = 'Publisher';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "studio_publisher_grants");

            // Chỉ khôi phục được ràng buộc một Publisher khi dữ liệu đang có tối đa một Publisher hoạt động.
            migrationBuilder.CreateIndex(
                name: "ux_users_single_active_publisher",
                table: "users",
                column: "role",
                unique: true,
                filter: "role = 'Publisher' AND is_active = true");
        }
    }
}

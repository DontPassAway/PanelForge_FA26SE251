using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PanelForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PublisherStudioMemberRole : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Spec Q44: Publisher là thành viên Studio. Quyền phát hành đang hiệu lực thành dòng workspace_members vai
            // Publisher (bỏ qua người đã là thành viên Studio, giữ vai hiện có); SystemRole.Publisher không còn.
            migrationBuilder.Sql("""
                INSERT INTO workspace_members (id, workspace_id, user_id, role, status, joined_at, created_at, created_by, is_deleted)
                SELECT gen_random_uuid(), g.workspace_id, g.publisher_user_id, 'Publisher', 'Active', g.granted_at, now(), 'migration:Q44', false
                FROM (SELECT DISTINCT ON (workspace_id, publisher_user_id) workspace_id, publisher_user_id, granted_at
                      FROM studio_publisher_grants
                      WHERE revoked_at IS NULL AND is_deleted = false
                      ORDER BY workspace_id, publisher_user_id, granted_at) g
                WHERE NOT EXISTS (SELECT 1 FROM workspace_members m
                                  WHERE m.workspace_id = g.workspace_id AND m.user_id = g.publisher_user_id AND m.is_deleted = false);
                """);
            migrationBuilder.Sql("UPDATE users SET role = 'User' WHERE role = 'Publisher';");
            // Bảng studio_publisher_grants giữ lại làm lịch sử (append-only), không còn ánh xạ trong model.
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Không khôi phục SystemRole.Publisher: không phân biệt được tài khoản nào từng là Publisher hệ thống.
        }
    }
}

namespace PanelForge.Domain.Enums;

/// <summary>
/// Platform-level role gán trực tiếp trên bảng users (E-11).
/// Gồm:
///   - User      : người dùng thông thường (mặc định khi đăng ký).
///   - Admin     : quản trị viên hệ thống. Quản lý tài khoản, CanCreateStudio, cấu hình AI và audit log;
///                 KHÔNG có WorkspaceRole và KHÔNG có quyền tạo/sửa nội dung trong bất kỳ Studio nào (BR-07).
/// Publisher không còn là vai hệ thống: là <see cref="WorkspaceRole.Publisher"/> trong từng Studio (spec Q44).
/// </summary>
public enum SystemRole
{
    User,
    Admin
}

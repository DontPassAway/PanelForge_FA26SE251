namespace PanelForge.Domain.Enums;

public enum WorkspaceRole
{
    Producer,
    Writer,
    Artist,
    Letterer,
    Editor,
    /// <summary>
    /// Vai cấp Studio (spec Q44, 2026-12-05): Producer/Owner mời như Producer/Member. Đặt giá, phát hành / hẹn giờ ấn bản và xem
    /// doanh thu trong Studio; không có quyền sản xuất và không gán vào Series.
    /// </summary>
    Publisher,
    /// <summary>
    /// Thành viên Studio chưa có vai trò chuyên môn (spec D10). Vai trò Writer/Artist/Letterer/Editor chỉ gán theo
    /// từng Series qua khe việc (<c>series_work_slots</c>, plan 41); ở cấp Studio chỉ có Producer hoặc Member.
    /// </summary>
    Member
}

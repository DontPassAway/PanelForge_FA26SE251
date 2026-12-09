namespace PanelForge.Domain.Enums;

/// <summary>
/// Kiểu màu Producer chọn khi tạo Series (TASK-53, Kiên chốt 2026-12-07): quyết định công đoạn Color có bật không
/// và trang nào của mỗi chương có việc Color.
/// </summary>
public enum SeriesColorMode
{
    /// <summary>Trang đen trắng, công đoạn Color tắt.</summary>
    Monochrome = 0,
    /// <summary>Mọi trang đều tô màu.</summary>
    FullColor = 1,
    /// <summary>Chỉ N trang đầu mỗi chương tô màu (N = <c>Series.ColorFirstPageCount</c>).</summary>
    ColorFirstPages = 2
}

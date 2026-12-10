namespace PanelForge.Domain.Enums;

/// <summary>
/// Trạng thái của một Panel ở một stage trên dashboard tiến độ (CF2 mục 6.3), suy từ trạng thái ô lưới của trang.
/// InReview / Approved / ChangesRequested do CF3 (cổng duyệt) chuyển.
/// </summary>
public enum StageProgressStatus
{
    InProgress = 1,
    Submitted = 2,
    InReview = 3,
    ChangesRequested = 4,
    Approved = 5
}

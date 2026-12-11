namespace PanelForge.Domain.Enums;

/// <summary>
/// Bài nộp có ảnh AI ở bước không cổng duyệt (luật 2, KE_HOACH_AI_SINH_ANH mục 4/19, TASK-425.22). Producer chọn theo Series.
/// </summary>
public enum AiReviewMode
{
    /// <summary>Mặc định: giữ ô ở trạng thái chờ duyệt, Editor duyệt ngay như bước có cổng.</summary>
    HoldForReview = 0,
    /// <summary>Cho ô qua bước kèm dấu AI; Editor xác nhận gộp các dấu trước khi duyệt cổng kế tiếp của trang/chương.</summary>
    PassWithMark = 1
}

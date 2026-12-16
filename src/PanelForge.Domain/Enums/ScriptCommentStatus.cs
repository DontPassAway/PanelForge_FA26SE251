namespace PanelForge.Domain.Enums;

/// <summary>Trạng thái góp ý kịch bản (spec V3 §5.7), suy từ các mốc thời gian của <c>ScriptComment</c>, không lưu cột riêng.</summary>
public enum ScriptCommentStatus
{
    Open = 1,
    /// <summary>Người góp ý đã mở lại sau khi Writer đóng (GY-4), chờ Writer xử lý lần hai.</summary>
    Reopened = 2,
    /// <summary>Writer đã đóng (Fixed hoặc Kept).</summary>
    Resolved = 3,
    Withdrawn = 4,
    /// <summary>GY-6: còn mở khi kịch bản khoá ở Gate 1; chỉ giữ lịch sử, không tính vào việc tồn.</summary>
    UnresolvedAtFreeze = 5
}

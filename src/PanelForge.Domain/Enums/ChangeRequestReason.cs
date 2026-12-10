namespace PanelForge.Domain.Enums;

/// <summary>
/// Lý do có sẵn của một mục yêu cầu sửa, để đếm thành chỉ số (KE_HOACH_AI_SINH_ANH mục 17; TASK-425.36). Mục không chọn lý do = <see cref="None"/>.
/// </summary>
public enum ChangeRequestReason
{
    None = 0,
    /// <summary>Bản Lên nét / Tô phẳng có AI lệch so với bản đã duyệt của bước trước (AI tự thêm, bớt hay đổi chi tiết).</summary>
    AiDeviatesFromPreviousStage = 1
}

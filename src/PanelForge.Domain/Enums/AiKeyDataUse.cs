namespace PanelForge.Domain.Enums;

/// <summary>
/// Loại gói của khoá API AI do Admin khai báo (KE_HOACH_AI_SINH_ANH mục 14, rủi ro NDA mục 18; TASK-425.33): nhà cung cấp có được
/// dùng dữ liệu gửi lên (kịch bản, ảnh nháp) để huấn luyện không. Producer thấy cạnh công tắc AI trước khi bật cho Series.
/// </summary>
public enum AiKeyDataUse
{
    /// <summary>Admin chưa khai báo.</summary>
    Unknown = 0,
    /// <summary>Gói miễn phí: nhà cung cấp có thể dùng dữ liệu để huấn luyện.</summary>
    FreeMayTrain = 1,
    /// <summary>Gói trả phí: không dùng dữ liệu để huấn luyện.</summary>
    PaidNoTraining = 2
}

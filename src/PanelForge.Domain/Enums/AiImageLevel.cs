namespace PanelForge.Domain.Enums;

/// <summary>
/// Mức AI sinh ảnh Producer chọn cho từng Series (KE_HOACH_AI_SINH_ANH mục 5). Series mới mặc định <see cref="Off"/>.
/// </summary>
public enum AiImageLevel
{
    /// <summary>AI sinh ảnh vắng mặt ở Series này.</summary>
    Off = 0,
    /// <summary>AI chỉ cho ảnh xem bên cạnh; không ảnh AI nào được gắn vào bản nộp.</summary>
    SuggestOnly = 1,
    /// <summary>AI làm nháp cho bước đang làm; người được giao bước đó dùng ảnh làm version mới.</summary>
    DraftPerStep = 2
}

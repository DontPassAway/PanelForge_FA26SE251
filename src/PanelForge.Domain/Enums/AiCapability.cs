namespace PanelForge.Domain.Enums;

/// <summary>
/// Loại việc AI có tuyến riêng (plan 24, spec Q50). Mỗi loại một API chính và tối đa một API dự phòng.
/// Plan 28: chỉ còn một "AI" cho mọi tác vụ chữ, kể cả dịch (<see cref="Text"/>); Ảnh giữ tuyến riêng vì cần model ảnh.
/// </summary>
public enum AiCapability
{
    Text = 1,
    Image = 2,
    /// <summary>Đã bỏ (plan 28): dịch đi tuyến <see cref="Text"/>. Giữ số vì dòng ai_routes cũ còn giá trị này; không đọc.</summary>
    Translation = 3
}

public static class AiCapabilities
{
    /// <summary>Tuyến Admin đặt được và đang đọc.</summary>
    public static readonly AiCapability[] Active = [AiCapability.Text, AiCapability.Image];

    public static bool IsActive(AiCapability capability) => capability is AiCapability.Text or AiCapability.Image;
}

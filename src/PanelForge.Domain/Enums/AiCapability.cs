namespace PanelForge.Domain.Enums;

/// <summary>
/// Loại việc AI có tuyến riêng (plan 24, spec Q50). Mỗi loại một API chính và tối đa một API dự phòng.
/// Plan 28: chỉ còn một "AI" cho mọi tác vụ chữ, kể cả dịch (<see cref="Text"/>); Ảnh giữ tuyến riêng vì cần model ảnh.
/// Số 3 (tuyến Dịch cũ) đã xoá cùng dữ liệu ở migration RemoveTranslationRouteAndQuota; không dùng lại.
/// </summary>
public enum AiCapability
{
    Text = 1,
    Image = 2
}

public static class AiCapabilities
{
    /// <summary>Tuyến Admin đặt được.</summary>
    public static readonly AiCapability[] Active = [AiCapability.Text, AiCapability.Image];

    /// <summary>Chặn số enum lạ từ API (vd 3 của tuyến Dịch cũ).</summary>
    public static bool IsActive(AiCapability capability) => capability is AiCapability.Text or AiCapability.Image;
}

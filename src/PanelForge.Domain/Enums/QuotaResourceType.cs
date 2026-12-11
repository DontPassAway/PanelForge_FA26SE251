namespace PanelForge.Domain.Enums;

/// <summary>Loại tài nguyên Admin cấp cho Studio (OPS-20, OPS-21). Lưu dạng số; không đổi số cũ.</summary>
public enum QuotaResourceType
{
    /// <summary>Dung lượng lưu trữ (byte), cột <c>studio_workspaces.storage_quota_bytes</c>.</summary>
    Storage = 1,
    /// <summary>Token AI mỗi tháng, cột <c>workspace_ai_configs.monthly_token_quota</c>.</summary>
    AiTokens = 2,
    /// <summary>Ảnh AI mỗi tháng, cột <c>workspace_ai_configs.monthly_image_quota</c>.</summary>
    AiImages = 3,
    /// <summary>Lượt gọi AI mỗi tháng, cột <c>workspace_ai_configs.monthly_request_quota</c> (OPS-24).</summary>
    AiRequests = 4,
    /// <summary>Đã bỏ (plan 28): dịch tiêu token AI chung. Giữ số để đọc yêu cầu cũ; không cấp, không nhận yêu cầu mới.</summary>
    TranslationCharacters = 5,
    /// <summary>Đã bỏ (plan 28), như <see cref="TranslationCharacters"/>.</summary>
    TranslationTokens = 6
}

public static class QuotaResourceTypes
{
    public const string RetiredMessage = "Hạn mức dịch riêng đã bỏ: dịch dùng chung token AI của Studio.";

    public static bool IsRetired(QuotaResourceType type) =>
        type is QuotaResourceType.TranslationCharacters or QuotaResourceType.TranslationTokens;
}

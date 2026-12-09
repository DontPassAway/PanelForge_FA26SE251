using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Ai;

/// <summary>
/// Một API AI do Administrator khai báo (Gemini hoặc OpenAI). Nhiều Workspace có thể dùng chung một credential
/// qua <see cref="Workspaces.WorkspaceAiConfig.ProviderCredentialId"/>. Key luôn lưu dạng đã mã hoá (IAiKeyProtector).
/// </summary>
public class AiProviderCredential : BaseEntity
{
    public const string Gemini = "Gemini";
    public const string OpenAi = "OpenAI";

    public string Name { get; private set; } = default!;
    public string ProviderType { get; private set; } = default!;
    /// <summary>Không còn dùng từ khi bỏ Cloudflare (plan 24); giữ cột cho bản ghi cũ.</summary>
    public string? AccountId { get; private set; }
    public string ApiKeyEncrypted { get; private set; } = default!;
    /// <summary>Model văn bản/vision, vd. gemini-3.8-flash hoặc gpt-5-mini.</summary>
    public string TextModel { get; private set; } = default!;
    /// <summary>Model sinh ảnh (tuỳ chọn), vd. gemini-2.5-flash-image hoặc gpt-image-2. Null = dùng cấu hình ảnh mặc định của hệ thống.</summary>
    public string? ImageModel { get; private set; }
    /// <summary>Model ảnh dự phòng cùng nhà cung cấp, đã thử ở Đợt 0; chạy khi model chính lỗi (TASK-425.34). Null = không có.</summary>
    public string? ImageFallbackModel { get; private set; }
    public bool IsEnabled { get; private set; } = true;
    /// <summary>Loại gói Admin khai báo: nhà cung cấp có dùng dữ liệu để huấn luyện không (TASK-425.33).</summary>
    public AiKeyDataUse DataUse { get; private set; }
    /// <summary>Số ngày nhà cung cấp lưu log yêu cầu (Admin khai báo theo điều khoản gói); null = chưa rõ.</summary>
    public int? LogRetentionDays { get; private set; }

    private AiProviderCredential() { }

    /// <summary>Nền tảng chỉ dùng hai nhà cung cấp: Gemini (tuyến chính) và OpenAI (dự phòng). Bản ghi Cloudflare cũ không còn được chọn.</summary>
    public static bool IsKnownProvider(string? p) => p is Gemini or OpenAi;

    public static AiProviderCredential Create(string name, string providerType, string? accountId, string apiKeyEncrypted,
        string textModel, string? imageModel, string? imageFallbackModel = null) => new()
    {
        Name = name.Trim(),
        ProviderType = providerType,
        AccountId = Clean(accountId),
        ApiKeyEncrypted = apiKeyEncrypted,
        TextModel = textModel.Trim(),
        ImageModel = Clean(imageModel),
        ImageFallbackModel = Clean(imageModel) is null ? null : Clean(imageFallbackModel),
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
    };

    /// <summary><paramref name="apiKeyEncrypted"/> null = giữ key cũ.</summary>
    public void Update(string name, string? accountId, string? apiKeyEncrypted, string textModel, string? imageModel, bool isEnabled,
        string? imageFallbackModel = null)
    {
        Name = name.Trim();
        AccountId = Clean(accountId);
        if (apiKeyEncrypted is not null) ApiKeyEncrypted = apiKeyEncrypted;
        TextModel = textModel.Trim();
        ImageModel = Clean(imageModel);
        ImageFallbackModel = ImageModel is null ? null : Clean(imageFallbackModel);
        IsEnabled = isEnabled;
        UpdatedAt = DateTime.UtcNow;
    }

    public const int MaxLogRetentionDays = 3650;

    /// <summary>Khai báo loại gói và thời gian lưu log (TASK-425.33); thông tin cho Producer, không chặn việc gọi AI.</summary>
    public void SetDataPolicy(AiKeyDataUse dataUse, int? logRetentionDays)
    {
        if (!Enum.IsDefined(dataUse)) throw new ArgumentOutOfRangeException(nameof(dataUse));
        if (logRetentionDays is < 0 or > MaxLogRetentionDays) throw new ArgumentOutOfRangeException(nameof(logRetentionDays));
        DataUse = dataUse;
        LogRetentionDays = logRetentionDays;
        UpdatedAt = DateTime.UtcNow;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

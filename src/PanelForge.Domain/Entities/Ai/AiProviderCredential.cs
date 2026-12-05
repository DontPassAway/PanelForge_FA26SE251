using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Ai;

/// <summary>
/// Một API AI do Administrator khai báo (Gemini hoặc Cloudflare Workers AI). Nhiều Workspace có thể dùng chung một credential
/// qua <see cref="Workspaces.WorkspaceAiConfig.ProviderCredentialId"/>. Key luôn lưu dạng đã mã hoá (IAiKeyProtector).
/// </summary>
public class AiProviderCredential : BaseEntity
{
    public const string Gemini = "Gemini";
    public const string Cloudflare = "Cloudflare";
    public const string OpenAi = "OpenAI";

    public string Name { get; private set; } = default!;
    public string ProviderType { get; private set; } = default!;
    /// <summary>Chỉ Cloudflare dùng (Account ID trên dash.cloudflare.com).</summary>
    public string? AccountId { get; private set; }
    public string ApiKeyEncrypted { get; private set; } = default!;
    /// <summary>Model văn bản/vision, vd. gemini-3.8-flash hoặc @cf/meta/llama-3.3-70b-instruct-fp8-fast.</summary>
    public string TextModel { get; private set; } = default!;
    /// <summary>Model sinh ảnh (tuỳ chọn), vd. @cf/black-forest-labs/flux-1-schnell. Null = dùng cấu hình ảnh mặc định của hệ thống.</summary>
    public string? ImageModel { get; private set; }
    /// <summary>Model ảnh dự phòng cùng nhà cung cấp, đã thử ở Đợt 0; chạy khi model chính lỗi (TASK-425.34). Null = không có.</summary>
    public string? ImageFallbackModel { get; private set; }
    public bool IsEnabled { get; private set; } = true;
    /// <summary>TASK-355: API chữ dùng cho Studio chưa tự chọn API. Tối đa một credential (unique index lọc).</summary>
    public bool IsDefaultText { get; private set; }
    /// <summary>TASK-355: API ảnh dùng cho Studio chưa tự chọn API ảnh. Tối đa một credential.</summary>
    public bool IsDefaultImage { get; private set; }
    /// <summary>Loại gói Admin khai báo: nhà cung cấp có dùng dữ liệu để huấn luyện không (TASK-425.33).</summary>
    public AiKeyDataUse DataUse { get; private set; }
    /// <summary>Số ngày nhà cung cấp lưu log yêu cầu (Admin khai báo theo điều khoản gói); null = chưa rõ.</summary>
    public int? LogRetentionDays { get; private set; }

    private AiProviderCredential() { }

    public void SetDefaultText(bool value) { IsDefaultText = value; UpdatedAt = DateTime.UtcNow; }
    public void SetDefaultImage(bool value) { IsDefaultImage = value; UpdatedAt = DateTime.UtcNow; }

    public static bool IsKnownProvider(string? p) => p is Gemini or Cloudflare or OpenAi;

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

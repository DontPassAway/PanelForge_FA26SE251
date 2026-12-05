namespace PanelForge.Application.Features.AiConfig.Models;

public sealed record WorkspaceAiConfigDto(
    Guid Id,
    Guid WorkspaceId,
    string Provider,
    bool HasApiKey,
    bool IsEnabled,
    long MonthlyTokenQuota,
    long UsedTokensCurrentMonth,
    IReadOnlyList<string> AllowedModels,
    DateTime? LastResetAt,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    long MonthlyImageQuota = 0,
    long UsedImagesCurrentMonth = 0,
    bool ApiKeyUsable = false,
    Guid? ProviderCredentialId = null,
    Guid? ImageProviderCredentialId = null,
    long DailyImageQuota = 0,
    long UsedImagesToday = 0,
    bool ImageQuotaWarning = false,   // đã dùng từ 80% quota ảnh tháng hoặc ngày
    IReadOnlyList<string>? ImageBlockedTerms = null,   // từ cấm của Studio cho prompt sinh ảnh (TASK-425.32)
    // TASK-425.33: khai báo của khoá sinh ảnh Studio đang dùng, hiện cạnh công tắc AI
    PanelForge.Domain.Enums.AiKeyDataUse ImageKeyDataUse = PanelForge.Domain.Enums.AiKeyDataUse.Unknown,
    int? ImageKeyLogRetentionDays = null
);

/// <summary>Producer đặt lại toàn bộ danh sách từ cấm cho prompt sinh ảnh (TASK-425.32). Mẫu cài sẵn luôn áp dụng, không cần ghi.</summary>
public sealed record SetAiImageBlockedTermsRequest(IReadOnlyList<string> Terms);

/// <param name="MonthlyTokenQuota">Không còn dùng ở màn Cấu hình AI (đặt ở màn Tài nguyên); null = giữ nguyên.</param>
public sealed record UpdateWorkspaceAiConfigRequest(
    bool IsEnabled,
    long? MonthlyTokenQuota,
    IReadOnlyList<string> AllowedModels,
    long? MonthlyImageQuota = null,
    long? DailyImageQuota = null   // null = giữ nguyên, 0 = không giới hạn
);

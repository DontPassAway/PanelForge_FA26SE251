namespace PanelForge.Application.Features.AiConfig.Models;

/// <summary>
/// Cấu hình AI của một Studio: công tắc, hạn mức, từ cấm. API dùng theo tuyến nền tảng (plan 24), Studio chỉ xem
/// <see cref="Routes"/> để biết API nào nhận dữ liệu của mình.
/// </summary>
public sealed record WorkspaceAiConfigDto(
    Guid Id,
    Guid WorkspaceId,
    bool IsEnabled,
    long MonthlyTokenQuota,
    long UsedTokensCurrentMonth,
    DateTime? LastResetAt,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    long MonthlyImageQuota,
    long UsedImagesCurrentMonth,
    long DailyImageQuota,
    long UsedImagesToday,
    bool ImageQuotaWarning,   // đã dùng từ 80% quota ảnh tháng hoặc ngày
    IReadOnlyList<string> ImageBlockedTerms,   // từ cấm của Studio cho prompt sinh ảnh (TASK-425.32)
    IReadOnlyList<AiRouteDto> Routes);

/// <summary>Producer đặt lại toàn bộ danh sách từ cấm cho prompt sinh ảnh (TASK-425.32). Mẫu cài sẵn luôn áp dụng, không cần ghi.</summary>
public sealed record SetAiImageBlockedTermsRequest(IReadOnlyList<string> Terms);

/// <param name="MonthlyTokenQuota">Không còn dùng ở màn Cấu hình AI (đặt ở màn Tài nguyên); null = giữ nguyên.</param>
public sealed record UpdateWorkspaceAiConfigRequest(
    bool IsEnabled,
    long? MonthlyTokenQuota,
    long? MonthlyImageQuota = null,
    long? DailyImageQuota = null   // null = giữ nguyên, 0 = không giới hạn
);

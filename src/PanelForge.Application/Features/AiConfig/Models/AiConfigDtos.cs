namespace PanelForge.Application.Features.AiConfig.Models;

/// <summary>
/// Cấu hình AI của một Studio: hạn mức, từ cấm. Studio không có công tắc AI riêng (2026-12-09). API dùng theo tuyến nền tảng (plan 24), Studio chỉ xem
/// <see cref="Routes"/> để biết API nào nhận dữ liệu của mình.
/// </summary>
public sealed record WorkspaceAiConfigDto(
    Guid Id,
    Guid WorkspaceId,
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

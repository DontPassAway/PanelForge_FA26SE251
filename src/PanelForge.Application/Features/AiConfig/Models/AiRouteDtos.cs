using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiConfig.Models;

/// <summary>Một API trong tuyến. Model là model chữ (Chữ, Dịch) hoặc model ảnh (Ảnh). Không có key.</summary>
public sealed record AiRouteApiDto(
    Guid Id, string Name, string ProviderType, string? Model, string? FallbackModel, bool IsEnabled,
    AiKeyDataUse DataUse, int? LogRetentionDays);

/// <summary>
/// Tuyến của một loại việc AI (plan 24). Primary null = Admin chưa đặt, gọi AI loại này trả AI_NOT_CONFIGURED.
/// Version là xmin, gửi lại khi đổi tuyến để chặn hai Admin ghi đè nhau.
/// </summary>
public sealed record AiRouteDto(
    AiCapability Capability,
    AiRouteApiDto? Primary,
    AiRouteApiDto? Fallback,
    DateTime? LastFallbackAt,
    int FallbackCount24h,
    uint? Version,
    DateTime? UpdatedAtUtc,
    bool IsEnabled = true);

public sealed record UpdateAiRouteRequest(Guid PrimaryCredentialId, Guid? FallbackCredentialId, uint? Version);

public sealed record SetAiRouteEnabledRequest(bool IsEnabled, uint? Version);

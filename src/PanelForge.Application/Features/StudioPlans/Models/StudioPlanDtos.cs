namespace PanelForge.Application.Features.StudioPlans.Models;

/// <summary>Gói Studio đang bán, hiển thị ở trang Pricing (D13).</summary>
public sealed record StudioPlanDto(
    Guid Id,
    string Name,
    string? Description,
    int PriceVnd,
    long StorageBytes,
    long AiTokens,
    bool IsHighlighted,
    int SortOrder);

/// <summary>Gói Studio cho màn Admin: kèm gói đã ẩn, người sửa cuối và số lượt mua.</summary>
public sealed record AdminStudioPlanDto(
    Guid Id,
    string Name,
    string? Description,
    int PriceVnd,
    long StorageBytes,
    long AiTokens,
    bool IsHighlighted,
    int SortOrder,
    bool IsActive,
    int PurchaseCount,
    DateTime UpdatedAt,
    string? ChangedByName);

public sealed record AdminStudioPlansDto(
    IReadOnlyList<AdminStudioPlanDto> Plans,
    int MinPriceVnd,
    int MaxPriceVnd,
    int NameMaxLength,
    int DescriptionMaxLength);

public sealed record SaveStudioPlanRequest(
    string Name,
    string? Description,
    int PriceVnd,
    long StorageBytes,
    long AiTokens,
    bool IsHighlighted,
    int SortOrder,
    bool IsActive);

public sealed record PurchaseStudioPlanRequest(int ExpectedPriceVnd);

/// <param name="OpenedStudio">true khi lần mua này cấp quyền tạo Studio (lần mua đầu).</param>
public sealed record PurchaseStudioPlanResponse(
    Guid PlanId,
    string PlanName,
    int PriceVnd,
    long StorageBytesAdded,
    long AiTokensAdded,
    int RemainingBalanceVnd,
    string OrderCode,
    bool OpenedStudio,
    bool CanCreateStudio);

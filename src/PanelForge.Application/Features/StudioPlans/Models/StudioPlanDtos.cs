using PanelForge.Domain.Enums;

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
    int SortOrder,
    StudioPlanKind Kind,
    int? MaxStudios);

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
    string? ChangedByName,
    StudioPlanKind Kind,
    int? MaxStudios);

public sealed record AdminStudioPlansDto(
    IReadOnlyList<AdminStudioPlanDto> Plans,
    int MinPriceVnd,
    int MaxPriceVnd,
    int NameMaxLength,
    int DescriptionMaxLength,
    int MaxStudiosLimit);

/// <param name="Kind">Chỉ dùng khi tạo gói; loại của gói đã có không đổi được (giao dịch cũ hiểu theo loại lúc mua).</param>
public sealed record SaveStudioPlanRequest(
    string Name,
    string? Description,
    int PriceVnd,
    long StorageBytes,
    long AiTokens,
    bool IsHighlighted,
    int SortOrder,
    bool IsActive,
    StudioPlanKind Kind = StudioPlanKind.OpenStudio,
    int? MaxStudios = null);

public sealed record PurchaseStudioPlanRequest(int ExpectedPriceVnd);

/// <param name="OpenedStudio">true khi lần mua này cấp quyền tạo Studio (lần mua đầu).</param>
/// <param name="MaxStudios">Số Studio được tạo sau lần mua này (null = không giới hạn).</param>
/// <param name="OrderCode">Mã giao dịch Ví; rỗng khi nhận gói Miễn phí (không có giao dịch).</param>
public sealed record PurchaseStudioPlanResponse(
    Guid PlanId,
    string PlanName,
    int PriceVnd,
    long StorageBytesAdded,
    long AiTokensAdded,
    int RemainingBalanceVnd,
    string OrderCode,
    bool OpenedStudio,
    bool CanCreateStudio,
    int? MaxStudios = null);

namespace PanelForge.Application.Features.StudioResources.Models;

/// <summary>Dung lượng trong kho Producer: tổng đã mua, đã chia cho các Studio, còn lại để chia tiếp.</summary>
public sealed record ResourceBudgetDto(long Total, long Allocated, long Remaining);

/// <summary>Token trong kho Producer: mọi Studio của chủ kho dùng chung, không chia (2026-12-09).</summary>
public sealed record TokenPoolDto(long Total, long Used, long Remaining);

/// <summary>
/// Phần dung lượng một Studio được chia và đang dùng (quota 0 = không giới hạn, Studio tạo trước khi có kho),
/// cùng số token Studio này đã dùng từ kho chung.
/// </summary>
public sealed record StudioAllocationDto(
    Guid WorkspaceId,
    string Name,
    long StorageQuotaBytes,
    long UsedStorageBytes,
    long UsedTokens);

/// <summary>
/// GET /api/workspaces/resources — kho tài nguyên của Producer đang đăng nhập (D12).
/// <paramref name="HasPool"/> = false: chưa có kho (cấp quyền trước D12), Storage/Tokens null và Studio mới
/// nhận hạn mức mặc định như trước. <paramref name="SuggestedStorageBytes"/>: dung lượng mặc định của chính sách Admin,
/// kẹp theo phần kho còn lại khi đã có kho. Đơn giá null = Admin chưa mở bán tài nguyên.
/// </summary>
public sealed record StudioResourcesDto(
    bool HasPool,
    ResourceBudgetDto? Storage,
    TokenPoolDto? Tokens,
    IReadOnlyList<StudioAllocationDto> Studios,
    long SuggestedStorageBytes,
    int? PricePerGbVnd = null,
    int? PricePerMillionTokensVnd = null,
    int? MaxStudios = null);

public sealed record AllocateStudioResourcesRequest(long StorageQuotaBytes);

/// <summary>Producer mua thêm bằng Ví: số GB và số triệu token; <c>ExpectedTotalVnd</c> lệch giá hiện hành → 409.</summary>
public sealed record PurchaseStudioResourcesRequest(int StorageGb, int TokenMillions, int ExpectedTotalVnd);

public sealed record PurchaseStudioResourcesResponse(
    int TotalVnd,
    int RemainingBalanceVnd,
    string OrderCode,
    StudioResourcesDto Resources);

/// <summary>Đơn giá tài nguyên cho màn Admin (null = chưa bán).</summary>
public sealed record AdminStudioResourcePriceDto(
    int? PricePerGbVnd,
    int? PricePerMillionTokensVnd,
    DateTime? ChangedAt,
    string? ChangedByName,
    int MinPriceVnd,
    int MaxPriceVnd);

public sealed record SetStudioResourcePriceRequest(int PricePerGbVnd, int PricePerMillionTokensVnd);


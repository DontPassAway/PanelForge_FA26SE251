using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Payments;

/// <summary>
/// Một gói Studio trong danh mục Admin bán cho người dùng (D13, 2026-11-28; thay giá gói duy nhất của D11).
/// Mua lần đầu: được quyền tạo Studio và nhận tài nguyên của gói vào kho (<see cref="Workspaces.StudioResourcePool"/>);
/// mua tiếp: chỉ cộng tài nguyên. Gói không bị xóa (giao dịch cũ trỏ tới gói), Admin ẩn gói bằng <see cref="IsActive"/>.
/// Giá và tài nguyên lúc mua được chụp lại trên giao dịch và audit log, nên sửa gói không đổi lịch sử.
/// OPS-43 (2026-12-08): gói có loại <see cref="StudioPlanKind"/>.
/// Q67 (2026-12-22): mọi gói phải từ <see cref="MinPriceVnd"/>. Gói mở Studio 0đ có từ trước chỉ còn lưu được ở
/// trạng thái ẩn, để Admin cất gói mà lịch sử lượt nhận không đổi giá.
/// </summary>
public class StudioPlan : BaseEntity
{
    public const int MinPriceVnd = 1_000;
    public const int MaxPriceVnd = 50_000_000;
    public const int NameMaxLength = 80;
    public const int DescriptionMaxLength = 500;
    public const long MaxStorageBytes = 10L * 1024 * 1024 * 1024 * 1024; // 10 TB
    public const long MaxAiTokens = 10_000_000_000;
    public const int MaxStudiosLimit = 100;

    public StudioPlanKind Kind { get; private set; } = StudioPlanKind.OpenStudio;
    public string Name { get; private set; } = default!;
    public string? Description { get; private set; }
    public int PriceVnd { get; private set; }
    public long StorageBytes { get; private set; }
    public long AiTokens { get; private set; }
    /// <summary>
    /// Số Studio tối đa người có gói được tạo (OPS-43). Chỉ gói mở Studio có; gói mua thêm luôn null.
    /// Người mua nhiều gói được số lớn nhất, không cộng dồn.
    /// </summary>
    public int? MaxStudios { get; private set; }
    public bool IsHighlighted { get; private set; }
    public int SortOrder { get; private set; }
    public bool IsActive { get; private set; }
    public Guid ChangedByUserId { get; private set; }

    public bool IsFree => PriceVnd == 0;

    private StudioPlan() { }

    public static StudioPlan Create(
        StudioPlanKind kind, string name, string? description, int priceVnd, long storageBytes, long aiTokens, int? maxStudios,
        bool isHighlighted, int sortOrder, bool isActive, Guid changedByUserId)
    {
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind), "Loại gói không hợp lệ.");
        var plan = new StudioPlan { Kind = kind };
        plan.Apply(name, description, priceVnd, storageBytes, aiTokens, maxStudios, isHighlighted, sortOrder, isActive, changedByUserId,
            allowFree: false);
        return plan;
    }

    public void Update(
        string name, string? description, int priceVnd, long storageBytes, long aiTokens, int? maxStudios,
        bool isHighlighted, int sortOrder, bool isActive, Guid changedByUserId)
    {
        Apply(name, description, priceVnd, storageBytes, aiTokens, maxStudios, isHighlighted, sortOrder, isActive, changedByUserId,
            allowFree: IsFree && !isActive);
        UpdatedAt = DateTime.UtcNow;
    }

    private void Apply(
        string name, string? description, int priceVnd, long storageBytes, long aiTokens, int? maxStudios,
        bool isHighlighted, int sortOrder, bool isActive, Guid changedByUserId, bool allowFree)
    {
        var trimmedName = name?.Trim();
        if (string.IsNullOrEmpty(trimmedName) || trimmedName.Length > NameMaxLength)
            throw new ArgumentException($"Tên gói phải có từ 1 đến {NameMaxLength} ký tự.", nameof(name));

        var trimmedDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (trimmedDescription?.Length > DescriptionMaxLength)
            throw new ArgumentException($"Mô tả gói tối đa {DescriptionMaxLength} ký tự.", nameof(description));

        if (!(allowFree && priceVnd == 0) && priceVnd is < MinPriceVnd or > MaxPriceVnd)
            throw new ArgumentOutOfRangeException(nameof(priceVnd),
                $"Giá {(Kind == StudioPlanKind.OpenStudio ? "gói mở Studio" : "gói mua thêm")} phải từ {MinPriceVnd:N0}đ đến {MaxPriceVnd:N0}đ.");

        // Gói phải cho người mua ít nhất một loại tài nguyên, nếu không thì là bán quyền rỗng.
        if (storageBytes is < 0 or > MaxStorageBytes || aiTokens is < 0 or > MaxAiTokens || storageBytes + aiTokens == 0)
            throw new ArgumentOutOfRangeException(nameof(storageBytes),
                "Gói phải kèm dung lượng lưu trữ hoặc token AI, trong giới hạn cho phép.");

        if (Kind == StudioPlanKind.OpenStudio && maxStudios is not (>= 1 and <= MaxStudiosLimit))
            throw new ArgumentOutOfRangeException(nameof(maxStudios),
                $"Gói mở Studio phải cho tạo từ 1 đến {MaxStudiosLimit} Studio.");

        Name = trimmedName;
        MaxStudios = Kind == StudioPlanKind.OpenStudio ? maxStudios : null;
        Description = trimmedDescription;
        PriceVnd = priceVnd;
        StorageBytes = storageBytes;
        AiTokens = aiTokens;
        IsHighlighted = isHighlighted;
        SortOrder = sortOrder;
        IsActive = isActive;
        ChangedByUserId = changedByUserId;
    }
}

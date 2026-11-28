using PanelForge.Domain.Common;

namespace PanelForge.Domain.Entities.Payments;

/// <summary>
/// Một gói Studio trong danh mục Admin bán cho người dùng (D13, 2026-11-28; thay giá gói duy nhất của D11).
/// Mua lần đầu: được quyền tạo Studio và nhận tài nguyên của gói vào kho (<see cref="Workspaces.StudioResourcePool"/>);
/// mua tiếp: chỉ cộng tài nguyên. Gói không bị xóa (giao dịch cũ trỏ tới gói), Admin ẩn gói bằng <see cref="IsActive"/>.
/// Giá và tài nguyên lúc mua được chụp lại trên giao dịch và audit log, nên sửa gói không đổi lịch sử.
/// </summary>
public class StudioPlan : BaseEntity
{
    public const int MinPriceVnd = 1_000;
    public const int MaxPriceVnd = 50_000_000;
    public const int NameMaxLength = 80;
    public const int DescriptionMaxLength = 500;
    public const long MaxStorageBytes = 10L * 1024 * 1024 * 1024 * 1024; // 10 TB
    public const long MaxAiTokens = 10_000_000_000;

    public string Name { get; private set; } = default!;
    public string? Description { get; private set; }
    public int PriceVnd { get; private set; }
    public long StorageBytes { get; private set; }
    public long AiTokens { get; private set; }
    public bool IsHighlighted { get; private set; }
    public int SortOrder { get; private set; }
    public bool IsActive { get; private set; }
    public Guid ChangedByUserId { get; private set; }

    private StudioPlan() { }

    public static StudioPlan Create(
        string name, string? description, int priceVnd, long storageBytes, long aiTokens,
        bool isHighlighted, int sortOrder, bool isActive, Guid changedByUserId)
    {
        var plan = new StudioPlan();
        plan.Apply(name, description, priceVnd, storageBytes, aiTokens, isHighlighted, sortOrder, isActive, changedByUserId);
        return plan;
    }

    public void Update(
        string name, string? description, int priceVnd, long storageBytes, long aiTokens,
        bool isHighlighted, int sortOrder, bool isActive, Guid changedByUserId)
    {
        Apply(name, description, priceVnd, storageBytes, aiTokens, isHighlighted, sortOrder, isActive, changedByUserId);
        UpdatedAt = DateTime.UtcNow;
    }

    private void Apply(
        string name, string? description, int priceVnd, long storageBytes, long aiTokens,
        bool isHighlighted, int sortOrder, bool isActive, Guid changedByUserId)
    {
        var trimmedName = name?.Trim();
        if (string.IsNullOrEmpty(trimmedName) || trimmedName.Length > NameMaxLength)
            throw new ArgumentException($"Tên gói phải có từ 1 đến {NameMaxLength} ký tự.", nameof(name));

        var trimmedDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (trimmedDescription?.Length > DescriptionMaxLength)
            throw new ArgumentException($"Mô tả gói tối đa {DescriptionMaxLength} ký tự.", nameof(description));

        if (priceVnd is < MinPriceVnd or > MaxPriceVnd)
            throw new ArgumentOutOfRangeException(nameof(priceVnd),
                $"Giá gói phải từ {MinPriceVnd:N0}đ đến {MaxPriceVnd:N0}đ.");

        // Gói phải cho người mua ít nhất một loại tài nguyên, nếu không thì là bán quyền rỗng.
        if (storageBytes is < 0 or > MaxStorageBytes || aiTokens is < 0 or > MaxAiTokens || storageBytes + aiTokens == 0)
            throw new ArgumentOutOfRangeException(nameof(storageBytes),
                "Gói phải kèm dung lượng lưu trữ hoặc token AI, trong giới hạn cho phép.");

        Name = trimmedName;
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

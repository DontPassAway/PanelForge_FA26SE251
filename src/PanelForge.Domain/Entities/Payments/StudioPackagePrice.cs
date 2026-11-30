using PanelForge.Domain.Common;

namespace PanelForge.Domain.Entities.Payments;

/// <summary>
/// Lịch sử giá gói mở Studio duy nhất của D11 (append-only). Từ D13 gói bán theo danh mục <see cref="StudioPlan"/>;
/// bảng này chỉ giữ lịch sử, giá mới nhất được chuyển thành gói đầu tiên khi migrate.
/// </summary>
public class StudioPackagePrice : BaseEntity
{
    public const int MinPriceVnd = 1_000;
    public const int MaxPriceVnd = 50_000_000;

    public int PriceVnd { get; private set; }
    public Guid ChangedByUserId { get; private set; }

    private StudioPackagePrice() { }

    public static StudioPackagePrice Create(int priceVnd, Guid changedByUserId)
    {
        if (priceVnd is < MinPriceVnd or > MaxPriceVnd)
            throw new ArgumentOutOfRangeException(nameof(priceVnd),
                $"Giá gói mở Studio phải từ {MinPriceVnd:N0}đ đến {MaxPriceVnd:N0}đ.");

        return new StudioPackagePrice { PriceVnd = priceVnd, ChangedByUserId = changedByUserId };
    }
}

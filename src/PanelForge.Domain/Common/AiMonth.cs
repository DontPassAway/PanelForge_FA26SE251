namespace PanelForge.Domain.Common;

/// <summary>
/// Kỳ tháng của mọi đồng hồ AI (token, ảnh, lượt gọi, báo cáo dùng AI) theo giờ Việt Nam UTC+7 (plan 28 Q9).
/// VN không đổi giờ theo mùa nên cộng 7 giờ là đủ. Mốc trả về là UTC để so trực tiếp với dữ liệu lưu UTC,
/// không phụ thuộc múi giờ của máy chủ.
/// </summary>
public static class AiMonth
{
    private static readonly TimeSpan VietnamOffset = TimeSpan.FromHours(7);

    public static DateTime Start(DateTime utc)
    {
        var local = utc + VietnamOffset;
        return new DateTime(local.Year, local.Month, 1, 0, 0, 0, DateTimeKind.Utc) - VietnamOffset;
    }

    public static DateTime Next(DateTime utc) => (Start(utc) + VietnamOffset).AddMonths(1) - VietnamOffset;

    public static bool IsSameMonth(DateTime utcA, DateTime utcB) => Start(utcA) == Start(utcB);
}

using FluentAssertions;
using PanelForge.Domain.Common;
using Xunit;

namespace PanelForge.UnitTests.Domain;

/// <summary>Plan 28 Q9: kỳ tháng của đồng hồ AI theo giờ VN (UTC+7).</summary>
public class AiMonthTests
{
    private static DateTime Utc(int y, int m, int d, int h, int min = 0) => new(y, m, d, h, min, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(2026, 11, 30, 16, 59, 2026, 10, 31, 17)] // 23:59 ngày 30/11 giờ VN: vẫn kỳ tháng 11
    [InlineData(2026, 11, 30, 17, 0, 2026, 11, 30, 17)]  // 00:00 ngày 1/12 giờ VN: mở kỳ tháng 12
    [InlineData(2026, 12, 15, 3, 0, 2026, 11, 30, 17)]
    [InlineData(2026, 12, 31, 18, 0, 2026, 12, 31, 17)]  // sang năm 2027 giờ VN
    public void Start_IsMidnightOfFirstDayInVietnam(int y, int m, int d, int h, int min, int sy, int sm, int sd, int sh)
    {
        var start = AiMonth.Start(Utc(y, m, d, h, min));

        start.Should().Be(Utc(sy, sm, sd, sh));
        start.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void Next_IsFirstDayOfFollowingVietnamMonth()
    {
        AiMonth.Next(Utc(2026, 11, 30, 16, 59)).Should().Be(Utc(2026, 11, 30, 17));
        AiMonth.Next(Utc(2026, 11, 30, 17)).Should().Be(Utc(2026, 12, 31, 17));
        AiMonth.Next(Utc(2027, 2, 10, 0)).Should().Be(Utc(2027, 2, 28, 17));
    }

    [Fact]
    public void IsSameMonth_SplitsAtVietnamMidnight_NotUtcMidnight()
    {
        AiMonth.IsSameMonth(Utc(2026, 11, 30, 17), Utc(2026, 12, 1, 1)).Should().BeTrue();
        AiMonth.IsSameMonth(Utc(2026, 11, 30, 16, 59), Utc(2026, 11, 30, 17)).Should().BeFalse();
    }
}

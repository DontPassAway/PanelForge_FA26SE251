using FluentAssertions;
using PanelForge.Application.Features.Catalog;
using Xunit;

namespace PanelForge.UnitTests.Application.Catalog;

/// <summary>TASK-41: lịch ra tập studio nhập tự do được chuẩn hóa thành thứ (ISO 1–7) + giờ cho app độc giả.</summary>
public class ReleaseScheduleParserTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NotSet_ReturnsNull(string? raw) => ReleaseScheduleParser.Parse(raw).Should().BeNull();

    [Theory]
    [InlineData("Hàng tuần vào Thứ 6", new[] { 5 }, null)]
    [InlineData("Thứ Hai và Thứ Năm lúc 19:30", new[] { 1, 4 }, "19:30")]
    [InlineData("T2 - T6 20h", new[] { 1, 2, 3, 4, 5 }, "20:00")]
    [InlineData("Chủ nhật 8 giờ tối", new[] { 7 }, "20:00")]
    [InlineData("thứ 7, CN 9h30 sáng", new[] { 6, 7 }, "09:30")]
    [InlineData("Hàng ngày 12h", new[] { 1, 2, 3, 4, 5, 6, 7 }, "12:00")]
    [InlineData("Every Friday", new[] { 5 }, null)]
    [InlineData("Mon to Wed 8pm", new[] { 1, 2, 3 }, "20:00")]
    [InlineData("Thu & Sat 12am", new[] { 4, 6 }, "00:00")]
    [InlineData("Fri - Mon", new[] { 1, 5, 6, 7 }, null)]
    public void FreeText_IsNormalized(string raw, int[] days, string? time)
    {
        var schedule = ReleaseScheduleParser.Parse(raw)!;

        schedule.Days.Should().Equal(days);
        schedule.Time.Should().Be(time);
        schedule.TimeZone.Should().Be(ReleaseScheduleParser.DefaultTimeZone);
        schedule.Text.Should().Be(raw);
    }

    [Fact]
    public void UnreadableText_KeepsTextWithoutDays()
    {
        var schedule = ReleaseScheduleParser.Parse("Ra tập khi có cảm hứng")!;

        schedule.Days.Should().BeEmpty();
        schedule.Time.Should().BeNull();
        schedule.Text.Should().Be("Ra tập khi có cảm hứng");
    }

    [Fact]
    public void Json_IsRead()
    {
        var schedule = ReleaseScheduleParser.Parse("""{"days":[5,0,"thứ 3"],"time":"21:15","timezone":"Asia/Tokyo"}""")!;

        schedule.Days.Should().Equal(2, 5, 7);
        schedule.Time.Should().Be("21:15");
        schedule.TimeZone.Should().Be("Asia/Tokyo");
    }
}

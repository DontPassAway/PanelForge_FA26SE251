using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workspaces;

namespace PanelForge.Application.Features.Workspaces.Common;

/// <summary>
/// SWS-D18: ngày làm việc của Studio theo múi giờ, cờ bỏ cuối tuần và ngày nghỉ. Ngày nghỉ bị bỏ trọn,
/// nên hạn và ngưỡng giờ không trôi qua cuối tuần hay ngày lễ. Quá hạn vẫn so với hạn thật, không qua lớp này.
/// </summary>
public sealed class StudioCalendar(TimeZoneInfo zone, bool skipWeekends, IReadOnlySet<DateOnly> holidays)
{
    private static readonly TimeOnly DayEndTime = new(23, 59);

    public TimeZoneInfo Zone => zone;

    public static async Task<StudioCalendar> LoadAsync(IPanelForgeDbContext db, Guid workspaceId, CancellationToken ct)
    {
        var studio = await db.StudioWorkspaces.AsNoTracking().Where(w => w.Id == workspaceId)
            .Select(w => new { w.TimeZone, w.SkipWeekends }).FirstOrDefaultAsync(ct);
        var days = await db.StudioHolidays.AsNoTracking().Where(h => h.WorkspaceId == workspaceId)
            .Select(h => h.Date).ToListAsync(ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(studio?.TimeZone ?? StudioWorkspace.DefaultTimeZone);
        return new StudioCalendar(zone, studio?.SkipWeekends ?? true, days.ToHashSet());
    }

    public bool IsWorkday(DateOnly day) =>
        !(skipWeekends && day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) && !holidays.Contains(day);

    public DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(AsUtc(utc), zone);

    public DateOnly LocalDate(DateTime utc) => DateOnly.FromDateTime(ToLocal(utc));

    // ponytail: giờ địa phương không hợp lệ lúc đổi giờ mùa hè sẽ ném lỗi; Studio mặc định ở VN không có DST.
    public DateTime ToUtc(DateOnly localDay, TimeOnly localTime) =>
        TimeZoneInfo.ConvertTimeToUtc(localDay.ToDateTime(localTime, DateTimeKind.Unspecified), zone);

    /// <summary>23:59 giờ Studio của ngày <paramref name="localDay"/>, đổi về UTC.</summary>
    public DateTime DayEnd(DateOnly localDay) => ToUtc(localDay, DayEndTime);

    /// <summary>Cộng (hoặc trừ khi âm) số ngày làm việc, giữ nguyên giờ địa phương.</summary>
    public DateTime AddWorkdays(DateTime utc, int days)
    {
        var local = ToLocal(utc);
        var day = DateOnly.FromDateTime(local);
        var step = Math.Sign(days);
        for (var left = Math.Abs(days); left > 0;)
        {
            day = day.AddDays(step);
            if (IsWorkday(day)) left--;
        }
        return ToUtc(day, TimeOnly.FromDateTime(local));
    }

    /// <summary>Số ngày làm việc trọn vẹn giữa hai mốc (cắt phần lẻ như <see cref="TimeSpan.Days"/>).</summary>
    public int WorkdaysBetween(DateTime fromUtc, DateTime toUtc) => (int)(WorkingHoursBetween(fromUtc, toUtc) / 24);

    /// <summary>Số giờ trôi qua, chỉ tính trong ngày làm việc; âm khi <paramref name="toUtc"/> trước <paramref name="fromUtc"/>.</summary>
    public double WorkingHoursBetween(DateTime fromUtc, DateTime toUtc)
    {
        if (AsUtc(toUtc) < AsUtc(fromUtc)) return -WorkingHoursBetween(toUtc, fromUtc);
        var from = ToLocal(fromUtc);
        var to = ToLocal(toUtc);
        var hours = 0.0;
        for (var day = from.Date; day < to; day = day.AddDays(1))
        {
            if (!IsWorkday(DateOnly.FromDateTime(day))) continue;
            var start = day < from ? from : day;
            var end = day.AddDays(1) > to ? to : day.AddDays(1);
            hours += (end - start).TotalHours;
        }
        return hours;
    }

    /// <summary>Hạn rơi vào ngày nghỉ lùi về 23:59 giờ Studio của ngày làm việc trước; ngày làm việc thì giữ nguyên.</summary>
    public DateTime PreviousWorkdayEnd(DateTime utc)
    {
        var day = LocalDate(utc);
        if (IsWorkday(day)) return AsUtc(utc);
        do day = day.AddDays(-1); while (!IsWorkday(day));
        return DayEnd(day);
    }

    private static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };
}

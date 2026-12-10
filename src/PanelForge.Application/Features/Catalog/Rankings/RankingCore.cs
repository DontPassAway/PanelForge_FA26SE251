using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Catalog.Rankings;

// Bảng xếp hạng công khai (BR-23/BR-24): chỉ tính từ sự kiện đọc thật trong chapter_views (append-only, có ViewedAt).
// Không ước lượng, không backfill: kỳ nào chưa có lịch sử thì báo UNAVAILABLE thay vì đoán.

public static class RankingTypes
{
    public const string Series = "series";
    public const string Chapter = "chapter";
    public static readonly IReadOnlyList<string> All = [Series, Chapter];
}

public static class RankingPeriods
{
    public const string Day = "day";
    public const string Week = "week";
    public const string Month = "month";
    public const string AllTime = "all";
    public const string Default = Week;
    public static readonly IReadOnlyList<string> All = [Day, Week, Month, AllTime];
}

public static class RankingMetrics
{
    /// <summary>Lượt đọc chương (một dòng chapter_views = một lượt, đã gộp đọc lại trong 30 phút).</summary>
    public const string Views = "views";
    public const string Default = Views;
    public static readonly IReadOnlyList<string> Supported = [Views];

    /// <summary>Metric FE có thể hỏi nhưng hệ thống chưa có dữ liệu theo kỳ → 400 METRIC_UNSUPPORTED (không trả 0 giả).</summary>
    public static readonly IReadOnlyDictionary<string, string> Unsupported = new Dictionary<string, string>
    {
        ["likes"] = "Hệ thống chưa có tính năng Thích (like). Danh sách Yêu thích (favorite) không phải lượt thích.",
        ["follows"] = "Chỉ có trạng thái Theo dõi hiện tại, không có lịch sử sự kiện theo dõi/bỏ theo dõi theo kỳ.",
        ["ratings"] = "Đánh giá sao có thể sửa/xoá, không có lịch sử theo kỳ nên chưa dùng để xếp hạng."
    };
}

public static class MovementStates
{
    public const string Up = "UP";
    public const string Down = "DOWN";
    public const string Unchanged = "UNCHANGED";
    public const string New = "NEW";
    public const string Unavailable = "UNAVAILABLE";
}

public static class RankingUnavailableReasons
{
    /// <summary>Kỳ all-time không có kỳ trước tương đương (chưa có snapshot).</summary>
    public const string AllTimeNoSnapshot = "ALL_TIME_NO_SNAPSHOT";
    /// <summary>Lượt đọc đầu tiên được ghi nhận muộn hơn đầu kỳ so sánh → kỳ trước không đủ dữ liệu.</summary>
    public const string InsufficientHistory = "INSUFFICIENT_HISTORY";
}

public static class RankingErrorCodes
{
    public const string InvalidParameter = ResultErrorCodes.Validation;
    public const string MetricUnsupported = "METRIC_UNSUPPORTED";
}

public static class RankingLimits
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;
    public const int DefaultTopLimit = 3;
    public const int MaxTopLimit = 10;
    public const int DefaultListLimit = 20;
    public const int MaxListLimit = 50;
    public const int DefaultTrendingLimit = 10;
    public const int TrendingWindowDays = 7;
    /// <summary>Series cần ít nhất chừng này lượt đọc trong 7 ngày gần nhất mới được xét trending (tránh 0→1 thành "tăng vô hạn").</summary>
    public const int TrendingMinCurrentReads = 3;
}

public static class PublicationStatuses
{
    public const string Ongoing = "ONGOING";
    public const string Completed = "COMPLETED";
    public static string Of(bool isCompleted) => isCompleted ? Completed : Ongoing;
}

/// <summary>
/// Ranh giới kỳ theo lịch của múi giờ nghiệp vụ. Hệ thống chưa có cấu hình múi giờ nào nên chọn Asia/Ho_Chi_Minh (UTC+7,
/// không đổi giờ mùa hè) — thị trường chính của PanelForge. Mốc lưu/so sánh luôn ở UTC, khoảng nửa mở [start, end).
/// </summary>
public static class BusinessClock
{
    public const string TimeZoneId = "Asia/Ho_Chi_Minh";
    public const string WeekStartsOn = "MONDAY";

    public static readonly TimeZoneInfo Zone = Resolve();

    private static TimeZoneInfo Resolve()
    {
        foreach (var id in new[] { TimeZoneId, "SE Asia Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }
        return TimeZoneInfo.CreateCustomTimeZone(TimeZoneId, TimeSpan.FromHours(7), TimeZoneId, TimeZoneId);
    }

    public static DateTime ToUtc(DateTime local) =>
        TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), Zone);

    public static DateTime ToLocal(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);
}

/// <summary>Kỳ hiện tại và kỳ trước tương đương (UTC). All-time: không có ranh giới và không có kỳ trước.</summary>
public sealed record RankingWindow(DateTime? Start, DateTime? End, DateTime? PreviousStart, DateTime? PreviousEnd)
{
    public static RankingWindow For(string period, DateTime utcNow)
    {
        if (period == RankingPeriods.AllTime) return new RankingWindow(null, null, null, null);

        var local = BusinessClock.ToLocal(utcNow);
        DateTime start, end, prevStart;
        switch (period)
        {
            case RankingPeriods.Day:
                start = local.Date;
                end = start.AddDays(1);
                prevStart = start.AddDays(-1);
                break;
            case RankingPeriods.Week:
                start = local.Date.AddDays(-(((int)local.DayOfWeek + 6) % 7)); // thứ Hai
                end = start.AddDays(7);
                prevStart = start.AddDays(-7);
                break;
            case RankingPeriods.Month:
                start = new DateTime(local.Year, local.Month, 1);
                end = start.AddMonths(1);
                prevStart = start.AddMonths(-1);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(period), period, null);
        }
        return new RankingWindow(
            BusinessClock.ToUtc(start), BusinessClock.ToUtc(end), BusinessClock.ToUtc(prevStart), BusinessClock.ToUtc(start));
    }
}

/// <summary>Tham số đã chuẩn hoá (chữ thường, mặc định đã áp dụng).</summary>
public sealed record RankingParameters(string RankingType, string Period, string Metric, string? Genre)
{
    /// <summary>Kiểm tra type/period/metric; trả lỗi (message, code) hoặc null nếu hợp lệ.</summary>
    public static (RankingParameters? Value, string? Error, string? Code) Parse(
        string? rankingType, string? period, string? metric, string? genre)
    {
        var type = Normalize(rankingType) ?? RankingTypes.Series;
        if (!RankingTypes.All.Contains(type))
            return (null, $"rankingType '{rankingType}' không hợp lệ. Giá trị hợp lệ: {string.Join(", ", RankingTypes.All)}.",
                RankingErrorCodes.InvalidParameter);

        var p = Normalize(period) ?? RankingPeriods.Default;
        if (!RankingPeriods.All.Contains(p))
            return (null, $"period '{period}' không hợp lệ. Giá trị hợp lệ: {string.Join(", ", RankingPeriods.All)}.",
                RankingErrorCodes.InvalidParameter);

        var m = Normalize(metric) ?? RankingMetrics.Default;
        if (RankingMetrics.Unsupported.TryGetValue(m, out var why))
            return (null, $"metric '{m}' chưa được hỗ trợ: {why}", RankingErrorCodes.MetricUnsupported);
        if (!RankingMetrics.Supported.Contains(m))
            return (null, $"metric '{metric}' không hợp lệ. Giá trị hợp lệ: {string.Join(", ", RankingMetrics.Supported)}.",
                RankingErrorCodes.InvalidParameter);

        return (new RankingParameters(type, p, m, string.IsNullOrWhiteSpace(genre) ? null : genre.Trim()), null, null);
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
}

/// <summary>Một mục đã xếp hạng (toàn bộ phạm vi lọc, trước phân trang).</summary>
public sealed record RankedEntry(Guid Id, long Reads, int Rank, int? PreviousRank, string Movement, int? RankDelta);

public sealed record RankingComputation(
    RankingParameters Parameters,
    RankingWindow Window,
    bool MovementAvailable,
    string? MovementUnavailableReason,
    DateTime? HistoryStartsAt,
    IReadOnlyList<RankedEntry> Entries);

/// <summary>
/// Lõi tính xếp hạng dùng chung cho danh sách, Top N và tổng quan: lọc → gom nhóm trên DB → sắp xếp toàn bộ → gán hạng.
/// Phân trang làm ở handler, sau cùng. Không phải service (theo quy ước repo): helper tĩnh như <see cref="ChapterReadAccess"/>.
/// </summary>
public static class RankingEngine
{
    /// <summary>Chương công khai: đã phát hành, đã tới giờ phát hành, chưa xoá, Series chưa xoá; lọc thể loại nếu có.</summary>
    public static IQueryable<Chapter> PublicChapters(IPanelForgeDbContext db, DateTime now, string? genre)
    {
        var q = db.Chapters.AsNoTracking()
            .Where(c => !c.IsDeleted && c.Status == ChapterStatus.HandedOffAndPublished
                        && c.PublishedAt != null && c.PublishedAt <= now && !c.Series.IsDeleted);
        if (genre is not null) q = q.Where(c => c.Series.Genre == genre);
        return q;
    }

    /// <summary>Thời điểm lượt đọc đầu tiên được ghi nhận (mốc bắt đầu có lịch sử); null = chưa có lượt nào.</summary>
    public static Task<DateTime?> HistoryStartAsync(IPanelForgeDbContext db, CancellationToken ct) =>
        db.ChapterViews.AsNoTracking().MinAsync(v => (DateTime?)v.ViewedAt, ct);

    /// <summary>Đếm lượt đọc theo Series hoặc theo chương, gom nhóm trên DB, chỉ trên chương công khai.</summary>
    public static async Task<Dictionary<Guid, long>> CountReadsAsync(
        IPanelForgeDbContext db, string rankingType, DateTime now, string? genre,
        DateTime? start, DateTime? end, CancellationToken ct)
    {
        var publicIds = PublicChapters(db, now, genre).Select(c => c.Id);
        var views = db.ChapterViews.AsNoTracking().Where(v => publicIds.Contains(v.ChapterId));
        if (start is { } s) views = views.Where(v => v.ViewedAt >= s);
        if (end is { } e) views = views.Where(v => v.ViewedAt < e);

        if (rankingType == RankingTypes.Series)
            return await views.GroupBy(v => v.SeriesId)
                .Select(g => new { g.Key, Count = g.LongCount() })
                .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

        return await views.GroupBy(v => v.ChapterId)
            .Select(g => new { g.Key, Count = g.LongCount() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
    }

    public static async Task<RankingComputation> ComputeAsync(
        IPanelForgeDbContext db, RankingParameters p, DateTime now, CancellationToken ct,
        DateTime? historyStart = null, bool historyLoaded = false)
    {
        var window = RankingWindow.For(p.Period, now);
        var current = await CountReadsAsync(db, p.RankingType, now, p.Genre, window.Start, window.End, ct);
        if (!historyLoaded) historyStart = await HistoryStartAsync(db, ct);

        string? unavailable = null;
        Dictionary<Guid, long> previous = [];
        if (p.Period == RankingPeriods.AllTime)
            unavailable = RankingUnavailableReasons.AllTimeNoSnapshot;
        else if (historyStart is null || historyStart > window.PreviousStart)
            unavailable = RankingUnavailableReasons.InsufficientHistory;
        else
            previous = await CountReadsAsync(db, p.RankingType, now, p.Genre, window.PreviousStart, window.PreviousEnd, ct);

        var keys = await SortKeysAsync(db, p.RankingType, current.Keys.Concat(previous.Keys).Distinct().ToList(), ct);
        var currentRanks = Rank(current, keys);
        var previousRanks = Rank(previous, keys).ToDictionary(r => r.Id, r => r.Rank);

        var entries = currentRanks.Select(r =>
        {
            if (unavailable is not null)
                return new RankedEntry(r.Id, r.Reads, r.Rank, null, MovementStates.Unavailable, null);
            if (!previousRanks.TryGetValue(r.Id, out var prev))
                return new RankedEntry(r.Id, r.Reads, r.Rank, null, MovementStates.New, null);
            var delta = prev - r.Rank;
            var state = delta > 0 ? MovementStates.Up : delta < 0 ? MovementStates.Down : MovementStates.Unchanged;
            return new RankedEntry(r.Id, r.Reads, r.Rank, prev, state, delta);
        }).ToList();

        return new RankingComputation(p, window, unavailable is null, unavailable, historyStart, entries);
    }

    /// <summary>Khoá sắp xếp ổn định khi hoà lượt đọc: Series → tên, id; chương → tên Series, số chương, id.</summary>
    private sealed record SortKey(string Primary, decimal Secondary);

    private static async Task<Dictionary<Guid, SortKey>> SortKeysAsync(
        IPanelForgeDbContext db, string rankingType, List<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        if (rankingType == RankingTypes.Series)
            return await db.Series.AsNoTracking().IgnoreQueryFilters()
                .Where(s => ids.Contains(s.Id))
                .Select(s => new { s.Id, s.Title })
                .ToDictionaryAsync(x => x.Id, x => new SortKey(x.Title, 0m), ct);

        return await db.Chapters.AsNoTracking().IgnoreQueryFilters()
            .Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, c.Series.Title, c.ChapterNumber })
            .ToDictionaryAsync(x => x.Id, x => new SortKey(x.Title, x.ChapterNumber), ct);
    }

    private sealed record RankRow(Guid Id, long Reads, int Rank);

    /// <summary>Lượt đọc giảm dần, rồi khoá ổn định; hạng liên tiếp 1..N (không trùng hạng) để nhất quán giữa các trang.</summary>
    private static List<RankRow> Rank(Dictionary<Guid, long> counts, Dictionary<Guid, SortKey> keys) =>
        counts.Where(kv => kv.Value > 0)
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => keys.GetValueOrDefault(kv.Key)?.Primary ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(kv => keys.GetValueOrDefault(kv.Key)?.Secondary ?? 0m)
            .ThenBy(kv => kv.Key)
            .Select((kv, i) => new RankRow(kv.Key, kv.Value, i + 1))
            .ToList();
}

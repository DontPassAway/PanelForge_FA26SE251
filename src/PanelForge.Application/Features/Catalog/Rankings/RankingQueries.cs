using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Catalog.Rankings;

// ─── DTOs (chỉ trường công khai) ─────────────────────────────────────────────

/// <param name="State">UP | DOWN | UNCHANGED | NEW | UNAVAILABLE.</param>
/// <param name="PreviousRank">Hạng ở kỳ trước; null khi NEW hoặc UNAVAILABLE.</param>
/// <param name="Delta">PreviousRank − Rank (dương = tăng hạng); null khi NEW hoặc UNAVAILABLE (không bao giờ 0 giả).</param>
public sealed record RankingMovementDto(string State, int? PreviousRank, int? Delta);

public sealed record RankingChapterRefDto(Guid ChapterId, decimal ChapterNumber, string? Title, DateTime? PublishedAt);

/// <summary>
/// Một dòng xếp hạng. <c>EntryType</c> = "series" (có <c>LatestChapter</c>, các trường Chapter* null)
/// hoặc "chapter" (có Chapter*, <c>LatestChapter</c> null).
/// </summary>
public sealed record RankingEntryDto(
    string EntryType,
    int Rank,
    string Metric,
    long MetricValue,
    long ReadCount,
    RankingMovementDto Movement,
    Guid SeriesId,
    string SeriesTitle,
    string? SeriesCoverUrl,
    string StudioName,
    IReadOnlyList<string> Genres,
    string PublicationStatus,
    RankingChapterRefDto? LatestChapter,
    Guid? ChapterId,
    decimal? ChapterNumber,
    string? ChapterTitle,
    string? ChapterCoverUrl,
    DateTime? ChapterPublishedAt,
    string? OriginAuthorName = null);

/// <summary>Cùng các trường với <c>PagedResult</c> (items, totalCount, pageIndex, pageSize, totalPages) cộng metadata kỳ.</summary>
public sealed record RankingPageDto(
    IReadOnlyList<RankingEntryDto> Items,
    int TotalCount,
    int PageIndex,
    int PageSize,
    int TotalPages,
    string RankingType,
    string Period,
    string Metric,
    string? Genre,
    DateTime? PeriodStart,
    DateTime? PeriodEnd,
    DateTime? PreviousPeriodStart,
    DateTime? PreviousPeriodEnd,
    bool MovementAvailable,
    string? MovementUnavailableReason,
    DateTime? HistoryStartsAt,
    string TimeZone,
    DateTime GeneratedAt);

// ─── Danh sách / Top N ───────────────────────────────────────────────────────

/// <summary>Bảng xếp hạng phân trang. Top N dùng chính query này với PageIndex = 1, PageSize = N.</summary>
public sealed record GetCatalogRankingsQuery(
    string? RankingType = null, string? Period = null, string? Metric = null, string? Genre = null,
    int PageIndex = 1, int PageSize = RankingLimits.DefaultPageSize, int MaxPageSize = RankingLimits.MaxPageSize,
    string PageSizeParameter = "pageSize")
    : IRequest<Result<RankingPageDto>>;

public sealed class GetCatalogRankingsQueryHandler : IRequestHandler<GetCatalogRankingsQuery, Result<RankingPageDto>>
{
    private readonly IPanelForgeDbContext _db;
    public GetCatalogRankingsQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<RankingPageDto>> Handle(GetCatalogRankingsQuery q, CancellationToken ct)
    {
        var (p, error, code) = RankingParameters.Parse(q.RankingType, q.Period, q.Metric, q.Genre);
        if (p is null) return Result<RankingPageDto>.Failure(error!, code);
        if (q.PageIndex < 1)
            return Result<RankingPageDto>.Failure("pageIndex phải ≥ 1.", RankingErrorCodes.InvalidParameter);
        if (q.PageSize < 1)
            return Result<RankingPageDto>.Failure($"{q.PageSizeParameter} phải ≥ 1.", RankingErrorCodes.InvalidParameter);
        var pageSize = Math.Min(q.PageSize, q.MaxPageSize);

        var now = DateTime.UtcNow;
        var ranking = await RankingEngine.ComputeAsync(_db, p, now, ct);

        var total = ranking.Entries.Count;
        var page = ranking.Entries.Skip(PaginationGuard.SafeSkip(q.PageIndex, pageSize)).Take(pageSize).ToList();
        var items = p.RankingType == RankingTypes.Series
            ? await RankingDetails.SeriesEntriesAsync(_db, page, p.Metric, now, ct)
            : await RankingDetails.ChapterEntriesAsync(_db, page, p.Metric, ct);

        var w = ranking.Window;
        return Result<RankingPageDto>.Success(new RankingPageDto(
            items, total, q.PageIndex, pageSize, (int)Math.Ceiling(total / (double)pageSize),
            p.RankingType, p.Period, p.Metric, p.Genre,
            w.Start, w.End, w.PreviousStart, w.PreviousEnd,
            ranking.MovementAvailable, ranking.MovementUnavailableReason, ranking.HistoryStartsAt,
            BusinessClock.TimeZoneId, now));
    }
}

/// <summary>Nạp thông tin hiển thị chỉ cho các mục của trang hiện tại (một query mỗi loại, không N+1).</summary>
internal static class RankingDetails
{
    public static async Task<List<RankingEntryDto>> SeriesEntriesAsync(
        IPanelForgeDbContext db, List<RankedEntry> page, string metric, DateTime now, CancellationToken ct)
    {
        if (page.Count == 0) return [];
        var ids = page.Select(e => e.Id).ToList();
        var rows = await SeriesCardsAsync(db, ids, now, ct);

        return page.Where(e => rows.ContainsKey(e.Id)).Select(e =>
        {
            var s = rows[e.Id];
            return new RankingEntryDto(
                RankingTypes.Series, e.Rank, metric, e.Reads, e.Reads, Movement(e),
                s.SeriesId, s.Title, s.CoverUrl, s.StudioName, s.Genres, s.PublicationStatus, s.LatestChapter,
                null, null, null, null, null, s.OriginAuthorName);
        }).ToList();
    }

    public static async Task<List<RankingEntryDto>> ChapterEntriesAsync(
        IPanelForgeDbContext db, List<RankedEntry> page, string metric, CancellationToken ct)
    {
        if (page.Count == 0) return [];
        var ids = page.Select(e => e.Id).ToList();
        var rows = await db.Chapters.AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .Select(c => new
            {
                c.Id, c.Title, c.ChapterNumber, c.PublishedAt, c.CoverImageSha256, c.SeriesId,
                SeriesTitle = c.Series.Title, SeriesCover = c.Series.CoverImageSha256, c.Series.Genre,
                StudioName = c.Series.Workspace.Name, c.Series.IsCompleted,
                OriginAuthorName = db.Users.Where(u => u.Id == c.Series.OriginAuthorUserId).Select(u => u.FullName).FirstOrDefault()
            })
            .ToDictionaryAsync(x => x.Id, ct);

        return page.Where(e => rows.ContainsKey(e.Id)).Select(e =>
        {
            var c = rows[e.Id];
            return new RankingEntryDto(
                RankingTypes.Chapter, e.Rank, metric, e.Reads, e.Reads, Movement(e),
                c.SeriesId, c.SeriesTitle, GetPublicSeriesCoverQueryHandler.CoverUrl(c.SeriesId, c.SeriesCover),
                c.StudioName, GenresOf(c.Genre), PublicationStatuses.Of(c.IsCompleted), null,
                c.Id, c.ChapterNumber, c.Title, GetPublicChapterCoverQueryHandler.CoverUrl(c.Id, c.CoverImageSha256),
                c.PublishedAt, c.OriginAuthorName);
        }).ToList();
    }

    internal sealed record SeriesCard(
        Guid SeriesId, string Title, string? CoverUrl, string StudioName, IReadOnlyList<string> Genres,
        string PublicationStatus, RankingChapterRefDto? LatestChapter, string? OriginAuthorName);

    /// <summary>Thẻ Series công khai + chương công khai mới nhất (theo PublishedAt, rồi số chương).</summary>
    internal static async Task<Dictionary<Guid, SeriesCard>> SeriesCardsAsync(
        IPanelForgeDbContext db, List<Guid> ids, DateTime now, CancellationToken ct)
    {
        var rows = await db.Series.AsNoTracking()
            .Where(s => ids.Contains(s.Id))
            .Select(s => new
            {
                s.Id, s.Title, s.CoverImageSha256, StudioName = s.Workspace.Name, s.Genre, s.IsCompleted,
                OriginAuthorName = db.Users.Where(u => u.Id == s.OriginAuthorUserId).Select(u => u.FullName).FirstOrDefault(),
                Latest = s.Chapters
                    .Where(c => c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt != null && c.PublishedAt <= now)
                    .OrderByDescending(c => c.PublishedAt).ThenByDescending(c => c.ChapterNumber)
                    .Select(c => new { c.Id, c.ChapterNumber, c.Title, c.PublishedAt })
                    .FirstOrDefault()
            })
            .ToListAsync(ct);

        return rows.ToDictionary(r => r.Id, r => new SeriesCard(
            r.Id, r.Title, GetPublicSeriesCoverQueryHandler.CoverUrl(r.Id, r.CoverImageSha256), r.StudioName,
            GenresOf(r.Genre), PublicationStatuses.Of(r.IsCompleted),
            r.Latest is null ? null : new RankingChapterRefDto(r.Latest.Id, r.Latest.ChapterNumber, r.Latest.Title, r.Latest.PublishedAt),
            r.OriginAuthorName));
    }

    private static IReadOnlyList<string> GenresOf(string genre) => genre == "" ? [] : [genre];

    private static RankingMovementDto Movement(RankedEntry e) => new(e.Movement, e.PreviousRank, e.RankDelta);
}

// ─── Tổng quan ───────────────────────────────────────────────────────────────

/// <param name="IsPlatformWide">false khi có lọc thể loại — số liệu chỉ của phạm vi lọc.</param>
/// <param name="TotalReads">Tổng lượt đọc trong kỳ của toàn phạm vi lọc (không phải của trang hiện tại).</param>
/// <param name="SeriesMovingUpCount">null khi kỳ không có so sánh (all-time / thiếu lịch sử).</param>
public sealed record RankingOverviewDto(
    string Period,
    string Metric,
    string? Genre,
    bool IsPlatformWide,
    DateTime? PeriodStart,
    DateTime? PeriodEnd,
    string TimeZone,
    long TotalReads,
    int EligibleSeriesCount,
    int EligibleChapterCount,
    int RankedSeriesCount,
    int RankedChapterCount,
    int? SeriesMovingUpCount,
    int? SeriesNewCount,
    int? ChapterMovingUpCount,
    int? ChapterNewCount,
    bool MovementAvailable,
    string? MovementUnavailableReason,
    DateTime? HistoryStartsAt,
    DateTime GeneratedAt);

public sealed record GetCatalogRankingOverviewQuery(string? Period = null, string? Metric = null, string? Genre = null)
    : IRequest<Result<RankingOverviewDto>>;

public sealed class GetCatalogRankingOverviewQueryHandler
    : IRequestHandler<GetCatalogRankingOverviewQuery, Result<RankingOverviewDto>>
{
    private readonly IPanelForgeDbContext _db;
    public GetCatalogRankingOverviewQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<RankingOverviewDto>> Handle(GetCatalogRankingOverviewQuery q, CancellationToken ct)
    {
        var (p, error, code) = RankingParameters.Parse(RankingTypes.Series, q.Period, q.Metric, q.Genre);
        if (p is null) return Result<RankingOverviewDto>.Failure(error!, code);

        var now = DateTime.UtcNow;
        var history = await RankingEngine.HistoryStartAsync(_db, ct);
        var series = await RankingEngine.ComputeAsync(_db, p, now, ct, history, historyLoaded: true);
        var chapters = await RankingEngine.ComputeAsync(_db, p with { RankingType = RankingTypes.Chapter }, now, ct, history, historyLoaded: true);

        var publicChapters = RankingEngine.PublicChapters(_db, now, p.Genre);
        var eligibleChapterCount = await publicChapters.CountAsync(ct);
        var eligibleSeriesCount = await publicChapters.Select(c => c.SeriesId).Distinct().CountAsync(ct);

        int? Count(RankingComputation r, string state) =>
            r.MovementAvailable ? r.Entries.Count(e => e.Movement == state) : null;

        return Result<RankingOverviewDto>.Success(new RankingOverviewDto(
            p.Period, p.Metric, p.Genre, p.Genre is null, series.Window.Start, series.Window.End, BusinessClock.TimeZoneId,
            chapters.Entries.Sum(e => e.Reads),
            eligibleSeriesCount, eligibleChapterCount,
            series.Entries.Count, chapters.Entries.Count,
            Count(series, MovementStates.Up), Count(series, MovementStates.New),
            Count(chapters, MovementStates.Up), Count(chapters, MovementStates.New),
            series.MovementAvailable, series.MovementUnavailableReason, history, now));
    }
}

// ─── Trending ────────────────────────────────────────────────────────────────

/// <param name="GrowthPercent">(Current − Previous) / Previous × 100, làm tròn 1 chữ số; null khi Previous = 0.</param>
/// <param name="ZeroBaseline">true khi 7 ngày trước đó không có lượt đọc nào (tăng từ 0, không tính %).</param>
public sealed record TrendingSeriesDto(
    int Rank,
    Guid SeriesId,
    string SeriesTitle,
    string? SeriesCoverUrl,
    string StudioName,
    IReadOnlyList<string> Genres,
    string PublicationStatus,
    RankingChapterRefDto? LatestChapter,
    long CurrentReads,
    long PreviousReads,
    long Growth,
    double? GrowthPercent,
    bool ZeroBaseline,
    string? OriginAuthorName = null);

public sealed record TrendingResponseDto(
    bool Available,
    string? UnavailableReason,
    DateTime CurrentWindowStart,
    DateTime CurrentWindowEnd,
    DateTime PreviousWindowStart,
    DateTime PreviousWindowEnd,
    int MinCurrentReads,
    string? Genre,
    DateTime? HistoryStartsAt,
    IReadOnlyList<TrendingSeriesDto> Items);

public sealed record GetTrendingSeriesQuery(int Limit = RankingLimits.DefaultTrendingLimit, string? Genre = null)
    : IRequest<Result<TrendingResponseDto>>;

/// <summary>
/// Trending = tăng trưởng lượt đọc của 7 ngày gần nhất [now−7d, now) so với 7 ngày trước đó [now−14d, now−7d).
/// Điều kiện: Current ≥ <see cref="RankingLimits.TrendingMinCurrentReads"/> và Growth &gt; 0. Sắp xếp: Growth giảm dần,
/// Current giảm dần, tên, id. Lịch sử chưa phủ đủ 14 ngày → Available = false, danh sách rỗng.
/// </summary>
public sealed class GetTrendingSeriesQueryHandler : IRequestHandler<GetTrendingSeriesQuery, Result<TrendingResponseDto>>
{
    private readonly IPanelForgeDbContext _db;
    public GetTrendingSeriesQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<TrendingResponseDto>> Handle(GetTrendingSeriesQuery q, CancellationToken ct)
    {
        if (q.Limit < 1) return Result<TrendingResponseDto>.Failure("limit phải ≥ 1.", RankingErrorCodes.InvalidParameter);
        var limit = Math.Min(q.Limit, RankingLimits.MaxListLimit);
        var genre = string.IsNullOrWhiteSpace(q.Genre) ? null : q.Genre.Trim();

        var now = DateTime.UtcNow;
        var curStart = now.AddDays(-RankingLimits.TrendingWindowDays);
        var prevStart = curStart.AddDays(-RankingLimits.TrendingWindowDays);
        var history = await RankingEngine.HistoryStartAsync(_db, ct);

        TrendingResponseDto Response(bool ok, string? reason, IReadOnlyList<TrendingSeriesDto> items) =>
            new(ok, reason, curStart, now, prevStart, curStart, RankingLimits.TrendingMinCurrentReads, genre, history, items);

        if (history is null || history > prevStart)
            return Result<TrendingResponseDto>.Success(Response(false, RankingUnavailableReasons.InsufficientHistory, []));

        var current = await RankingEngine.CountReadsAsync(_db, RankingTypes.Series, now, genre, curStart, now, ct);
        var previous = await RankingEngine.CountReadsAsync(_db, RankingTypes.Series, now, genre, prevStart, curStart, ct);

        var candidates = current
            .Select(kv => (Id: kv.Key, Cur: kv.Value, Prev: previous.GetValueOrDefault(kv.Key)))
            .Where(x => x.Cur >= RankingLimits.TrendingMinCurrentReads && x.Cur > x.Prev)
            .ToList();
        if (candidates.Count == 0) return Result<TrendingResponseDto>.Success(Response(true, null, []));

        var cards = await RankingDetails.SeriesCardsAsync(_db, candidates.Select(c => c.Id).ToList(), now, ct);
        var items = candidates
            .Where(c => cards.ContainsKey(c.Id))
            .OrderByDescending(c => c.Cur - c.Prev)
            .ThenByDescending(c => c.Cur)
            .ThenBy(c => cards[c.Id].Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Id)
            .Take(limit)
            .Select((c, i) =>
            {
                var s = cards[c.Id];
                return new TrendingSeriesDto(
                    i + 1, s.SeriesId, s.Title, s.CoverUrl, s.StudioName, s.Genres, s.PublicationStatus, s.LatestChapter,
                    c.Cur, c.Prev, c.Cur - c.Prev,
                    c.Prev > 0 ? Math.Round((c.Cur - c.Prev) * 100.0 / c.Prev, 1) : null,
                    c.Prev == 0, s.OriginAuthorName);
            })
            .ToList();

        return Result<TrendingResponseDto>.Success(Response(true, null, items));
    }
}

// ─── Mới phát hành ───────────────────────────────────────────────────────────

/// <summary>Một dòng mỗi Series, kèm chương công khai mới nhất; xếp theo PublishedAt của chương đó giảm dần.</summary>
public sealed record RecentlyReleasedSeriesDto(
    Guid SeriesId,
    string SeriesTitle,
    string? SeriesCoverUrl,
    string StudioName,
    IReadOnlyList<string> Genres,
    string PublicationStatus,
    RankingChapterRefDto LatestChapter,
    string? LatestChapterCoverUrl,
    string? OriginAuthorName = null);

public sealed record GetRecentlyReleasedQuery(int Limit = RankingLimits.DefaultListLimit, string? Genre = null)
    : IRequest<Result<IReadOnlyList<RecentlyReleasedSeriesDto>>>;

public sealed class GetRecentlyReleasedQueryHandler
    : IRequestHandler<GetRecentlyReleasedQuery, Result<IReadOnlyList<RecentlyReleasedSeriesDto>>>
{
    private readonly IPanelForgeDbContext _db;
    public GetRecentlyReleasedQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<RecentlyReleasedSeriesDto>>> Handle(GetRecentlyReleasedQuery q, CancellationToken ct)
    {
        if (q.Limit < 1)
            return Result<IReadOnlyList<RecentlyReleasedSeriesDto>>.Failure("limit phải ≥ 1.", RankingErrorCodes.InvalidParameter);
        var limit = Math.Min(q.Limit, RankingLimits.MaxListLimit);
        var genre = string.IsNullOrWhiteSpace(q.Genre) ? null : q.Genre.Trim();
        var now = DateTime.UtcNow;

        // Mốc thật là Chapter.PublishedAt (lúc phát hành / giờ hẹn đã tới), không phải UpdatedAt của bản nháp.
        var latest = RankingEngine.PublicChapters(_db, now, genre)
            .GroupBy(c => c.SeriesId)
            .Select(g => new { SeriesId = g.Key, LatestAt = g.Max(c => c.PublishedAt) });

        var rows = await latest
            .OrderByDescending(x => x.LatestAt).ThenBy(x => x.SeriesId)
            .Take(limit)
            .ToListAsync(ct);
        if (rows.Count == 0) return Result<IReadOnlyList<RecentlyReleasedSeriesDto>>.Success([]);

        var ids = rows.Select(r => r.SeriesId).ToList();
        var cards = await RankingDetails.SeriesCardsAsync(_db, ids, now, ct);
        var latestIds = cards.Values.Where(c => c.LatestChapter is not null).Select(c => c.LatestChapter!.ChapterId).ToList();
        var chapterCovers = await _db.Chapters.AsNoTracking()
            .Where(c => latestIds.Contains(c.Id))
            .Select(c => new { c.Id, c.CoverImageSha256 })
            .ToDictionaryAsync(x => x.Id, x => x.CoverImageSha256, ct);

        IReadOnlyList<RecentlyReleasedSeriesDto> items = rows
            .Where(r => cards.TryGetValue(r.SeriesId, out var c) && c.LatestChapter is not null)
            .Select(r =>
            {
                var s = cards[r.SeriesId];
                var ch = s.LatestChapter!;
                return new RecentlyReleasedSeriesDto(
                    s.SeriesId, s.Title, s.CoverUrl, s.StudioName, s.Genres, s.PublicationStatus, ch,
                    GetPublicChapterCoverQueryHandler.CoverUrl(ch.ChapterId, chapterCovers.GetValueOrDefault(ch.ChapterId)),
                    s.OriginAuthorName);
            })
            .ToList();
        return Result<IReadOnlyList<RecentlyReleasedSeriesDto>>.Success(items);
    }
}

// ─── Thể loại ────────────────────────────────────────────────────────────────

/// <param name="Id">Giá trị dùng cho tham số <c>genre</c> / <c>genreId</c> (thể loại lưu dạng tên trên Series, chưa có bảng riêng).</param>
/// <param name="SeriesCount">Số Series có ít nhất một chương công khai thuộc thể loại này.</param>
public sealed record CatalogGenreDto(string Id, string Name, int SeriesCount);

public sealed record GetCatalogGenresQuery : IRequest<Result<IReadOnlyList<CatalogGenreDto>>>;

public sealed class GetCatalogGenresQueryHandler : IRequestHandler<GetCatalogGenresQuery, Result<IReadOnlyList<CatalogGenreDto>>>
{
    private readonly IPanelForgeDbContext _db;
    public GetCatalogGenresQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<CatalogGenreDto>>> Handle(GetCatalogGenresQuery q, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var publicSeriesIds = RankingEngine.PublicChapters(_db, now, null).Select(c => c.SeriesId);
        var rows = await _db.Series.AsNoTracking()
            .Where(s => publicSeriesIds.Contains(s.Id) && s.Genre != "")
            .GroupBy(s => s.Genre)
            .Select(g => new { Genre = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        IReadOnlyList<CatalogGenreDto> items = rows
            .OrderByDescending(r => r.Count).ThenBy(r => r.Genre, StringComparer.OrdinalIgnoreCase)
            .Select(r => new CatalogGenreDto(r.Genre, r.Genre, r.Count))
            .ToList();
        return Result<IReadOnlyList<CatalogGenreDto>>.Success(items);
    }
}

// ─── Khả năng (capabilities) ─────────────────────────────────────────────────

public sealed record RankingMetricCapabilityDto(string Metric, bool Supported, string? Reason);

public sealed record RankingCapabilitiesDto(
    IReadOnlyList<string> RankingTypes,
    IReadOnlyList<string> Periods,
    string DefaultRankingType,
    string DefaultPeriod,
    string DefaultMetric,
    IReadOnlyList<RankingMetricCapabilityDto> Metrics,
    string TimeZone,
    string WeekStartsOn,
    int DefaultPageSize,
    int MaxPageSize,
    int MaxTopLimit,
    bool AllTimeMovementSupported,
    int TrendingWindowDays,
    int TrendingMinCurrentReads,
    DateTime? HistoryStartsAt,
    string GenreFilterParameter);

public sealed record GetRankingCapabilitiesQuery : IRequest<Result<RankingCapabilitiesDto>>;

public sealed class GetRankingCapabilitiesQueryHandler : IRequestHandler<GetRankingCapabilitiesQuery, Result<RankingCapabilitiesDto>>
{
    private readonly IPanelForgeDbContext _db;
    public GetRankingCapabilitiesQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<RankingCapabilitiesDto>> Handle(GetRankingCapabilitiesQuery q, CancellationToken ct)
    {
        var metrics = RankingMetrics.Supported.Select(m => new RankingMetricCapabilityDto(m, true, null))
            .Concat(RankingMetrics.Unsupported.Select(kv => new RankingMetricCapabilityDto(kv.Key, false, kv.Value)))
            .ToList();

        return Result<RankingCapabilitiesDto>.Success(new RankingCapabilitiesDto(
            RankingTypes.All, RankingPeriods.All, RankingTypes.Series, RankingPeriods.Default, RankingMetrics.Default,
            metrics, BusinessClock.TimeZoneId, BusinessClock.WeekStartsOn,
            RankingLimits.DefaultPageSize, RankingLimits.MaxPageSize, RankingLimits.MaxTopLimit,
            AllTimeMovementSupported: false,
            RankingLimits.TrendingWindowDays, RankingLimits.TrendingMinCurrentReads,
            await RankingEngine.HistoryStartAsync(_db, ct),
            "genre"));
    }
}

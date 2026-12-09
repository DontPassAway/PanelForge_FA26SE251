using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Readership;

/// <summary>
/// Bộ chỉ số 360° (BR-32). Views/Unique từ lượt mở chương; tỷ lệ đọc hết, thời gian đọc TB và Web/Mobile tính trên
/// <see cref="TrackedSessions"/> (phiên có gửi heartbeat). Doanh thu = tổng giao dịch mở khóa đã duyệt (VNĐ),
/// RPM = doanh thu / lượt xem × 1000. Rating: dòng chương dùng đánh giá chương, dòng bộ truyện/tổng dùng đánh giá bộ truyện.
/// </summary>
public sealed record ReadershipStatsDto(
    int Views,
    int UniqueReaders,
    int TrackedSessions,
    int CompletedReads,
    double CompletionRate,
    int AvgReadingTimeSeconds,
    int WebSessions,
    int MobileSessions,
    double WebShare,
    double MobileShare,
    double RatingAverage,
    int RatingCount,
    int Unlocks,
    decimal RevenueVnd,
    decimal Rpm);

public sealed record ReadershipLanguageDto(string Language, ReadershipStatsDto Stats);

public sealed record ReadershipChapterDto(
    Guid ChapterId, decimal ChapterNumber, string? Title, bool IsPublished, ReadershipStatsDto Stats,
    IReadOnlyDictionary<string, decimal>? RevenueByLanguage = null);

public sealed record ReadershipSeriesDto(
    Guid SeriesId, string Title, ReadershipStatsDto Stats, IReadOnlyList<ReadershipChapterDto> Chapters);

public sealed record ReadershipDashboardDto(
    DateTime? From,
    DateTime? To,
    string? Language,
    ReadershipStatsDto Totals,
    IReadOnlyList<ReadershipLanguageDto> ByLanguage,
    IReadOnlyList<ReadershipSeriesDto> Series);

/// <summary>
/// RDR-06: Owner 360° Dashboard của Studio — lọc theo bộ truyện, chương, ấn bản ngôn ngữ (vi/en/all) và kỳ [From, To).
/// Quyền (Producer + Admin giám sát) kiểm ở controller bằng <c>[RequireWorkspaceRole(Producer)]</c>.
/// </summary>
public sealed record GetReadershipDashboardQuery(
    Guid WorkspaceId,
    Guid? SeriesId = null,
    Guid? ChapterId = null,
    string? Language = null,
    DateTime? From = null,
    DateTime? To = null) : IRequest<Result<ReadershipDashboardDto>>;

public sealed class GetReadershipDashboardQueryHandler
    : IRequestHandler<GetReadershipDashboardQuery, Result<ReadershipDashboardDto>>
{
    private readonly IPanelForgeDbContext _db;

    public GetReadershipDashboardQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<ReadershipDashboardDto>> Handle(GetReadershipDashboardQuery q, CancellationToken ct)
    {
        string? lang = null;
        if (!string.IsNullOrWhiteSpace(q.Language) && !q.Language.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            lang = ContentLanguages.Normalize(q.Language);
            if (lang is null)
                return Result<ReadershipDashboardDto>.Failure("Ngôn ngữ không được hỗ trợ.", ResultErrorCodes.Validation);
        }
        var from = q.From is { } f ? DateTime.SpecifyKind(f, DateTimeKind.Utc) : (DateTime?)null;
        var to = q.To is { } t ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : (DateTime?)null;
        if (from is not null && to is not null && from >= to)
            return Result<ReadershipDashboardDto>.Failure("Khoảng thời gian không hợp lệ (from phải trước to).", ResultErrorCodes.Validation);

        var series = await _db.Series.AsNoTracking()
            .Where(s => s.WorkspaceId == q.WorkspaceId && (q.SeriesId == null || s.Id == q.SeriesId))
            .OrderBy(s => s.Title)
            .Select(s => new { s.Id, s.Title })
            .ToListAsync(ct);
        if (q.SeriesId is not null && series.Count == 0)
            return Result<ReadershipDashboardDto>.Failure("Không tìm thấy bộ truyện trong Studio.", ResultErrorCodes.NotFound);
        var seriesIds = series.Select(s => s.Id).ToList();

        var now = DateTime.UtcNow;
        var chapters = await _db.Chapters.AsNoTracking()
            .Where(c => seriesIds.Contains(c.SeriesId) && (q.ChapterId == null || c.Id == q.ChapterId))
            .OrderBy(c => c.ChapterNumber)
            .Select(c => new
            {
                c.Id, c.SeriesId, c.ChapterNumber, c.Title,
                IsPublished = c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt <= now
            })
            .ToListAsync(ct);
        if (q.ChapterId is not null && chapters.Count == 0)
            return Result<ReadershipDashboardDto>.Failure("Không tìm thấy chương trong Studio.", ResultErrorCodes.NotFound);
        var chapterIds = chapters.Select(c => c.Id).ToList();

        var views = await _db.ChapterViews.AsNoTracking()
            .Where(v => chapterIds.Contains(v.ChapterId)
                        && (lang == null || v.Language == lang)
                        && (from == null || v.ViewedAt >= from) && (to == null || v.ViewedAt < to))
            .GroupBy(v => new { v.ChapterId, v.Language, v.ViewerKey })
            .Select(g => new ViewRow(g.Key.ChapterId, g.Key.Language, g.Key.ViewerKey, g.Count()))
            .ToListAsync(ct);
        var sessions = await _db.ChapterReadSessions.AsNoTracking()
            .Where(s => chapterIds.Contains(s.ChapterId)
                        && (lang == null || s.Language == lang)
                        && (from == null || s.StartedAt >= from) && (to == null || s.StartedAt < to))
            .GroupBy(s => new { s.ChapterId, s.Language, s.Platform })
            .Select(g => new SessionRow(g.Key.ChapterId, g.Key.Language, g.Key.Platform,
                g.Count(), g.Count(s => s.Completed), g.Sum(s => (long)s.DwellSeconds)))
            .ToListAsync(ct);
        var unlocks = await _db.PaymentTransactions.AsNoTracking()
            .Where(x => x.ChapterId != null && chapterIds.Contains(x.ChapterId.Value) && !x.IsDeleted
                        && x.Status == PaymentTransactionStatus.Approved && x.Type == PaymentTransactionType.ChapterUnlock
                        && (lang == null || (x.Language ?? ContentLanguages.Original) == lang)
                        && (from == null || (x.ConfirmedAt ?? x.CreatedAt) >= from)
                        && (to == null || (x.ConfirmedAt ?? x.CreatedAt) < to))
            .GroupBy(x => new { ChapterId = x.ChapterId!.Value, Language = x.Language ?? ContentLanguages.Original })
            .Select(g => new UnlockRow(g.Key.ChapterId, g.Key.Language, g.Count(), g.Sum(x => x.AmountVnd)))
            .ToListAsync(ct);
        var chapterRatings = await _db.ChapterRatings.AsNoTracking()
            .Where(r => chapterIds.Contains(r.ChapterId) && !r.IsDeleted && (lang == null || r.Language == lang))
            .GroupBy(r => r.ChapterId)
            .Select(g => new RatingRow(g.Key, g.Count(), g.Sum(r => r.Stars)))
            .ToListAsync(ct);
        var seriesRatings = await _db.SeriesRatings.AsNoTracking()
            .Where(r => seriesIds.Contains(r.SeriesId) && !r.IsDeleted && (lang == null || r.Language == lang))
            .GroupBy(r => r.SeriesId)
            .Select(g => new RatingRow(g.Key, g.Count(), g.Sum(r => r.Stars)))
            .ToListAsync(ct);

        var seriesOfChapter = chapters.ToDictionary(c => c.Id, c => c.SeriesId);

        ReadershipStatsDto Stats(Func<Guid, string, bool> match, IEnumerable<RatingRow> ratings)
        {
            var v = views.Where(x => match(x.ChapterId, x.Language)).ToList();
            var s = sessions.Where(x => match(x.ChapterId, x.Language)).ToList();
            var u = unlocks.Where(x => match(x.ChapterId, x.Language)).ToList();
            var r = ratings.ToList();

            var viewCount = v.Sum(x => x.Count);
            var tracked = s.Sum(x => x.Count);
            var completed = s.Sum(x => x.Completed);
            var mobile = s.Where(x => x.Platform == ReaderPlatforms.Mobile).Sum(x => x.Count);
            var revenue = u.Sum(x => x.Amount);
            var ratingCount = r.Sum(x => x.Count);
            return new ReadershipStatsDto(
                viewCount,
                v.Select(x => x.ViewerKey).Distinct().Count(),
                tracked,
                completed,
                Percent(completed, tracked),
                tracked == 0 ? 0 : (int)Math.Round((double)s.Sum(x => x.Dwell) / tracked),
                tracked - mobile,
                mobile,
                Percent(tracked - mobile, tracked),
                Percent(mobile, tracked),
                ratingCount == 0 ? 0 : Math.Round((double)r.Sum(x => x.Sum) / ratingCount, 2),
                ratingCount,
                u.Sum(x => x.Count),
                revenue,
                viewCount == 0 ? 0 : Math.Round(revenue / viewCount * 1000m, 0));
        }

        var revenueByChapter = unlocks.ToLookup(x => x.ChapterId);
        var seriesDtos = series.Select(s =>
        {
            var chapterDtos = chapters.Where(c => c.SeriesId == s.Id)
                .Select(c => new ReadershipChapterDto(c.Id, c.ChapterNumber, c.Title, c.IsPublished,
                    Stats((cid, _) => cid == c.Id, chapterRatings.Where(r => r.Id == c.Id)),
                    revenueByChapter[c.Id].ToDictionary(x => x.Language, x => x.Amount)))
                .ToList();
            return new ReadershipSeriesDto(s.Id, s.Title,
                Stats((cid, _) => seriesOfChapter[cid] == s.Id, seriesRatings.Where(r => r.Id == s.Id)),
                chapterDtos);
        }).ToList();

        var languagesSeen = views.Select(x => x.Language)
            .Concat(sessions.Select(x => x.Language))
            .Concat(unlocks.Select(x => x.Language))
            .Distinct()
            .OrderBy(l => l == ContentLanguages.Original ? 0 : 1).ThenBy(l => l)
            .ToList();
        // Rating theo ngôn ngữ chỉ có ở mức tổng khi không lọc ngôn ngữ → để trống ở bảng phân bố ngôn ngữ.
        var byLanguage = languagesSeen
            .Select(l => new ReadershipLanguageDto(l, Stats((_, cl) => cl == l, [])))
            .ToList();

        return Result<ReadershipDashboardDto>.Success(new ReadershipDashboardDto(
            from, to, lang, Stats((_, _) => true, seriesRatings), byLanguage, seriesDtos));
    }

    private static double Percent(int part, int total) => total == 0 ? 0 : Math.Round(part * 100.0 / total, 2);

    private sealed record ViewRow(Guid ChapterId, string Language, string ViewerKey, int Count);
    private sealed record SessionRow(Guid ChapterId, string Language, string Platform, int Count, int Completed, long Dwell);
    private sealed record UnlockRow(Guid ChapterId, string Language, int Count, decimal Amount);
    private sealed record RatingRow(Guid Id, int Count, int Sum);
}

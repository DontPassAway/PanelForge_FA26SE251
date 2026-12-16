using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Series.Commands.SetSeriesCover;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Publisher.Queries.GetPublisherRevenue;

/// <summary>Doanh thu một bộ truyện (giao dịch mở khóa chương đã duyệt) kèm lượt đọc.</summary>
public sealed record PublisherSeriesRevenueDto(
    Guid SeriesId,
    string SeriesTitle,
    string? CoverUrl,
    Guid WorkspaceId,
    string WorkspaceName,
    decimal TotalRevenueVnd,
    decimal ChapterRevenueVnd,
    int PendingCount,
    int ChapterUnlocks,
    int TotalViews,
    int UniqueReaders);

public sealed record PublisherRevenueSummaryDto(
    decimal TotalRevenueVnd,
    decimal ChapterRevenueVnd,
    int PendingCount,
    int TotalViews,
    decimal VipRevenueVnd = 0m,
    decimal TopupRevenueVnd = 0m,
    decimal StudioPackageRevenueVnd = 0m,
    decimal StudioResourcesRevenueVnd = 0m);

/// <summary>GAP-06: doanh thu mở khóa chương, số lượt mở khóa và lượt đọc theo từng ấn bản ngôn ngữ.</summary>
/// <param name="Currency">Đơn vị tiền của <paramref name="RevenueAmount"/>; hiện chỉ VND (đa tiền tệ là GAP-04).</param>
public sealed record PublisherLanguageRevenueDto(
    string Language,
    string Currency,
    decimal RevenueAmount,
    int ChapterUnlocks,
    int Views);

/// <param name="Language">Ngôn ngữ đang lọc (null = mọi ngôn ngữ).</param>
/// <param name="ByLanguage">GAP-06: tách theo ngôn ngữ trên cùng tập bộ truyện đã lọc.</param>
/// <param name="TotalCount">Tổng số bộ truyện sau lọc; <c>Series</c> chỉ chứa trang hiện tại, <c>Summary</c>/<c>ByLanguage</c> tính trên toàn bộ.</param>
/// <param name="Page">Trang hiện tại; null khi không phân trang.</param>
/// <param name="PageSize">Cỡ trang; null khi không phân trang.</param>
public sealed record PublisherRevenueDto(
    PublisherRevenueSummaryDto Summary,
    IReadOnlyList<PublisherSeriesRevenueDto> Series,
    string? Language = null,
    IReadOnlyList<PublisherLanguageRevenueDto>? ByLanguage = null,
    int TotalCount = 0,
    int? Page = null,
    int? PageSize = null);

/// <summary>
/// Doanh thu mở khóa ấn bản theo bộ truyện trong các Studio của Publisher, có thể lọc theo ngôn ngữ.
/// </summary>
public sealed record GetPublisherRevenueQuery(
    Guid? WorkspaceId = null,
    string? Search = null,
    string? Language = null,
    IReadOnlyCollection<Guid>? ScopeWorkspaceIds = null,
    int? Page = null,
    int? PageSize = null)
    : IRequest<Result<PublisherRevenueDto>>;

public sealed class GetPublisherRevenueQueryHandler : IRequestHandler<GetPublisherRevenueQuery, Result<PublisherRevenueDto>>
{
    private readonly IPanelForgeDbContext _db;

    public GetPublisherRevenueQueryHandler(IPanelForgeDbContext db) => _db = db;

    public const string Currency = "VND";

    public async Task<Result<PublisherRevenueDto>> Handle(GetPublisherRevenueQuery q, CancellationToken ct)
    {
        string? language = null;
        if (!string.IsNullOrWhiteSpace(q.Language))
        {
            language = ContentLanguages.Normalize(q.Language);
            if (language is null)
                return Result<PublisherRevenueDto>.Failure(
                    $"Ngôn ngữ '{q.Language}' không được hỗ trợ.", ResultErrorCodes.Validation);
        }

        var seriesQuery = _db.Series.AsNoTracking();
        if (q.ScopeWorkspaceIds is { } scope)
            seriesQuery = seriesQuery.Where(s => scope.Contains(s.WorkspaceId));
        if (q.WorkspaceId.HasValue)
            seriesQuery = seriesQuery.Where(s => s.WorkspaceId == q.WorkspaceId.Value);
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var search = q.Search.Trim().ToLower();
            seriesQuery = seriesQuery.Where(s => s.Title.ToLower().Contains(search));
        }

        var series = await seriesQuery
            .Select(s => new { s.Id, s.Title, s.CoverImageSha256, s.WorkspaceId, WorkspaceName = s.Workspace.Name })
            .ToListAsync(ct);
        var ids = series.Select(s => s.Id).ToList();

        // Giao dịch mở khóa cũ không ghi ngôn ngữ = bản gốc (mua theo ngôn ngữ có từ BR-34).
        var txAll = await _db.PaymentTransactions.AsNoTracking()
            .Where(t => !t.IsDeleted && t.SeriesId != null && ids.Contains(t.SeriesId.Value) && t.Type == PaymentTransactionType.ChapterUnlock)
            .GroupBy(t => new { SeriesId = t.SeriesId!.Value, t.Type, t.Status, t.Language })
            .Select(g => new { g.Key.SeriesId, g.Key.Type, g.Key.Status, g.Key.Language, Count = g.Count(), Amount = g.Sum(t => t.AmountVnd) })
            .ToListAsync(ct);
        var txRows = txAll
            .Select(t => new { t.SeriesId, t.Type, t.Status, Language = ContentLanguages.Normalize(t.Language) ?? ContentLanguages.Original, t.Count, t.Amount })
            .ToList();
        var tx = txRows.Where(t => language is null || t.Language == language).ToList();

        var unlockRows = await _db.ChapterEntitlements.AsNoTracking()
            .Where(e => !e.IsDeleted && ids.Contains(e.SeriesId))
            .GroupBy(e => new { e.SeriesId, e.Language })
            .Select(g => new { g.Key.SeriesId, g.Key.Language, Count = g.Count() })
            .ToListAsync(ct);
        var chapterUnlocks = unlockRows
            .Where(x => language is null || x.Language == language)
            .GroupBy(x => x.SeriesId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Count));

        var views = await ReaderStats.ViewsBySeriesAsync(_db, ids, ct, language);
        var viewsByLanguage = await _db.ChapterViews.AsNoTracking()
            .Where(v => ids.Contains(v.SeriesId))
            .GroupBy(v => v.Language)
            .Select(g => new { Language = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Language, x => x.Count, ct);

        var rows = series.Select(s =>
        {
            decimal Sum(PaymentTransactionType type) => tx
                .Where(t => t.SeriesId == s.Id && t.Type == type && t.Status == PaymentTransactionStatus.Approved)
                .Sum(t => t.Amount);
            var chapterRevenue = Sum(PaymentTransactionType.ChapterUnlock);
            views.TryGetValue(s.Id, out var v);
            return new PublisherSeriesRevenueDto(
                s.Id, s.Title,
                SetSeriesCoverCommandHandler.CoverUrl(s.Id, s.CoverImageSha256),
                s.WorkspaceId, s.WorkspaceName,
                chapterRevenue, chapterRevenue,
                tx.Where(t => t.SeriesId == s.Id && t.Status == PaymentTransactionStatus.Pending).Sum(t => t.Count),
                chapterUnlocks.GetValueOrDefault(s.Id),
                v.Views, v.UniqueReaders);
        })
        .OrderByDescending(r => r.TotalRevenueVnd)
        .ThenBy(r => r.SeriesTitle)
        .ToList();

        var chapterRevenueTotal = rows.Sum(r => r.ChapterRevenueVnd);
        var summary = new PublisherRevenueSummaryDto(
            chapterRevenueTotal,
            chapterRevenueTotal,
            rows.Sum(r => r.PendingCount),
            rows.Sum(r => r.TotalViews));

        var byLanguage = ContentLanguages.All
            .Where(l => language is null || l == language)
            .Select(l => new PublisherLanguageRevenueDto(
                l,
                Currency,
                txRows.Where(t => t.Language == l && t.Status == PaymentTransactionStatus.Approved).Sum(t => t.Amount),
                unlockRows.Where(x => x.Language == l).Sum(x => x.Count),
                viewsByLanguage.GetValueOrDefault(l)))
            .ToList();

        // ponytail: phân trang sau khi tính doanh thu trong bộ nhớ vì thứ tự theo doanh thu; đẩy xuống SQL nếu số bộ truyện lớn.
        int? page = null, pageSize = null;
        var pageRows = rows;
        if (q.Page.HasValue || q.PageSize.HasValue)
        {
            page = Math.Max(1, q.Page ?? 1);
            pageSize = Math.Clamp(q.PageSize ?? 20, 1, 100);
            pageRows = rows.Skip(PaginationGuard.SafeSkip(page.Value, pageSize.Value)).Take(pageSize.Value).ToList();
        }

        return Result<PublisherRevenueDto>.Success(
            new PublisherRevenueDto(summary, pageRows, language, byLanguage, rows.Count, page, pageSize));
    }
}

/// <summary>Lượt đọc (bản ghi <c>ChapterView</c>) và số người đọc khác nhau theo bộ truyện / chương.</summary>
public static class ReaderStats
{
    /// <param name="language">GAP-06: chỉ đếm lượt đọc ấn bản ngôn ngữ này (null = mọi ngôn ngữ).</param>
    public static async Task<Dictionary<Guid, (int Views, int UniqueReaders)>> ViewsBySeriesAsync(
        IPanelForgeDbContext db, IReadOnlyCollection<Guid> seriesIds, CancellationToken ct, string? language = null)
    {
        var rows = await db.ChapterViews.AsNoTracking()
            .Where(v => seriesIds.Contains(v.SeriesId) && (language == null || v.Language == language))
            .GroupBy(v => v.SeriesId)
            .Select(g => new
            {
                SeriesId = g.Key,
                Views = g.Count(),
                UniqueReaders = g.Select(v => v.ViewerKey).Distinct().Count()
            })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.SeriesId, r => (r.Views, r.UniqueReaders));
    }

    public static async Task<Dictionary<Guid, (int Views, int UniqueReaders)>> ViewsByChapterAsync(
        IPanelForgeDbContext db, IReadOnlyCollection<Guid> seriesIds, CancellationToken ct)
    {
        var rows = await db.ChapterViews.AsNoTracking()
            .Where(v => seriesIds.Contains(v.SeriesId))
            .GroupBy(v => v.ChapterId)
            .Select(g => new
            {
                ChapterId = g.Key,
                Views = g.Count(),
                UniqueReaders = g.Select(v => v.ViewerKey).Distinct().Count()
            })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.ChapterId, r => (r.Views, r.UniqueReaders));
    }
}

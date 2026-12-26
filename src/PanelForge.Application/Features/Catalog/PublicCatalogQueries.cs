using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Models;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Catalog;

// BR-23 / BR-24: public catalog of Published Series, độc lập với workspace membership.
// Chỉ lộ thông tin đã công bố: Series có ít nhất một Chapter Published và danh sách các Chapter Published đó.
// Không bao giờ trả Series Bible, pipeline, thành viên hay Chapter chưa Published.

public sealed record PublicSeriesDto(
    Guid Id,
    string Title,
    string? Synopsis,
    string Genre,
    string Format,
    ReadingDirection ReadingDirection,
    string StudioName,
    int PublishedChapterCount,
    DateTime? LatestPublishedAt,
    string? CoverUrl = null,
    bool IsCompleted = false,
    DateTime? CreatedAt = null,
    int ViewCount = 0,
    int ViewsLast1Day = 0,
    int ViewsLast7Days = 0,
    int ViewsLast30Days = 0,
    IReadOnlyList<string>? AvailableLanguages = null,
    string OriginalLanguage = ContentLanguages.Original,
    ReaderLayout ReaderLayout = ReaderLayout.Paged,
    double RatingAverage = 0,
    int RatingCount = 0,
    PublicReleaseScheduleDto? ReleaseSchedule = null,
    /// <summary>COL-07: "Nguyên tác: …" của Series CoProduced; null = Series của Studio.</summary>
    string? OriginAuthorName = null);

/// <param name="CoverUrl">Ảnh bìa chương công khai (không cần đăng nhập); null = chương chưa có bìa.</param>
public sealed record PublicChapterDto(
    Guid Id,
    decimal ChapterNumber,
    string? Title,
    DateTime? PublishedAt,
    string? CoverUrl = null,
    bool IsLocked = false,
    decimal PriceVnd = 0m,
    bool IsUnlocked = true,
    bool IsFree = true,
    IReadOnlyList<PublicChapterLanguageDto>? Languages = null);

public sealed record PublicSeriesDetailDto(
    Guid Id,
    string Title,
    string? Synopsis,
    string Genre,
    string Format,
    ReadingDirection ReadingDirection,
    string StudioName,
    IReadOnlyList<PublicChapterDto> Chapters,
    string? CoverUrl = null,
    bool IsCompleted = false,
    DateTime? CreatedAt = null,
    int ViewCount = 0,
    double RatingAverage = 0,
    int RatingCount = 0,
    int? MyRating = null,
    string Language = ContentLanguages.Original,
    string OriginalLanguage = ContentLanguages.Original,
    ReaderLayout ReaderLayout = ReaderLayout.Paged,
    PublicReleaseScheduleDto? ReleaseSchedule = null,
    /// <summary>COL-07: "Nguyên tác: …" của Series CoProduced; null = Series của Studio.</summary>
    string? OriginAuthorName = null);

// ─── List ─────────────────────────────────────────────────────────────────────

/// <param name="Search">Tìm theo tên, tóm tắt Series hoặc tên Studio (không phân biệt hoa thường).</param>
/// <param name="Genre">Lọc chính xác theo thể loại.</param>
/// <param name="Language">GAP-05: chỉ trả Series có ít nhất một chương đã lên Catalog ở ngôn ngữ này (null = mọi ngôn ngữ).</param>
/// <param name="Status">Lọc trạng thái: <c>all</c> (mặc định), <c>ongoing</c> (đang ra) hoặc <c>completed</c> (hoàn thành).</param>
/// <param name="Sort">Thứ tự: <c>updated</c> (mặc định, chương mới phát hành gần nhất), <c>views</c> (tổng lượt đọc) hoặc <c>newest</c> (bộ truyện mới tạo).</param>
public sealed record GetPublicCatalogQuery(
    string? Search = null, string? Genre = null, int PageIndex = 1, int PageSize = 20, string? Language = null,
    string? Status = null, string? Sort = null)
    : IRequest<Result<PagedResult<PublicSeriesDto>>>;

/// <summary>Giá trị hợp lệ cho <see cref="GetPublicCatalogQuery.Status"/> và <see cref="GetPublicCatalogQuery.Sort"/>.</summary>
public static class PublicCatalogOptions
{
    public const string StatusAll = "all";
    public const string StatusOngoing = "ongoing";
    public const string StatusCompleted = "completed";
    public const string SortUpdated = "updated";
    public const string SortViews = "views";
    public const string SortNewest = "newest";

    public static readonly IReadOnlyList<string> Statuses = [StatusAll, StatusOngoing, StatusCompleted];
    public static readonly IReadOnlyList<string> Sorts = [SortUpdated, SortViews, SortNewest];
}

public sealed class GetPublicCatalogQueryHandler : IRequestHandler<GetPublicCatalogQuery, Result<PagedResult<PublicSeriesDto>>>
{
    private readonly IPanelForgeDbContext _dbContext;
    public GetPublicCatalogQueryHandler(IPanelForgeDbContext dbContext) => _dbContext = dbContext;

    public async Task<Result<PagedResult<PublicSeriesDto>>> Handle(GetPublicCatalogQuery q, CancellationToken ct)
    {
        var pageIndex = Math.Max(1, q.PageIndex);
        var pageSize = Math.Clamp(q.PageSize, 1, 50);
        var now = DateTime.UtcNow; // chương lên lịch (PublishedAt tương lai) chưa lộ ra cho Reader

        var status = string.IsNullOrWhiteSpace(q.Status) ? PublicCatalogOptions.StatusAll : q.Status.Trim().ToLowerInvariant();
        if (!PublicCatalogOptions.Statuses.Contains(status))
            return Result<PagedResult<PublicSeriesDto>>.Failure(
                $"Trạng thái '{q.Status}' không hợp lệ (all, ongoing, completed).", ResultErrorCodes.Validation);
        var sort = string.IsNullOrWhiteSpace(q.Sort) ? PublicCatalogOptions.SortUpdated : q.Sort.Trim().ToLowerInvariant();
        if (!PublicCatalogOptions.Sorts.Contains(sort))
            return Result<PagedResult<PublicSeriesDto>>.Failure(
                $"Cách sắp xếp '{q.Sort}' không hợp lệ (updated, views, newest).", ResultErrorCodes.Validation);

        // Apply the workspace visibility rule before counting and paging, just as the projection does.
        var query = _dbContext.Series.AsNoTracking()
            .Where(s => !s.Workspace.IsDeleted)
            .Where(s => s.Chapters.Any(c => c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt <= now));

        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var search = q.Search.Trim().ToLower();
            query = query.Where(s => s.Title.ToLower().Contains(search)
                || (s.Synopsis != null && s.Synopsis.ToLower().Contains(search))
                || s.Workspace.Name.ToLower().Contains(search));
        }

        if (!string.IsNullOrWhiteSpace(q.Genre))
        {
            var genre = q.Genre.Trim();
            query = query.Where(s => s.Genre == genre);
        }

        if (status == PublicCatalogOptions.StatusOngoing)
            query = query.Where(s => !s.IsCompleted);
        else if (status == PublicCatalogOptions.StatusCompleted)
            query = query.Where(s => s.IsCompleted);

        string? language = null;
        if (!string.IsNullOrWhiteSpace(q.Language))
        {
            language = ContentLanguages.Normalize(q.Language);
            if (language is null)
                return Result<PagedResult<PublicSeriesDto>>.Failure(
                    $"Ngôn ngữ '{q.Language}' không được hỗ trợ.", ResultErrorCodes.Validation);

            // Ấn bản gốc phát hành cùng chương; ấn bản dịch cần Published và đã tới giờ hẹn (GAP-01).
            query = query.Where(s => s.OriginalLanguage == language
                || _dbContext.ChapterEditions.Any(e =>
                    e.Chapter.SeriesId == s.Id && e.LanguageCode == language && !e.IsDeleted
                    && e.Status == EditionStatus.Published && (e.PublishedAt == null || e.PublishedAt <= now)
                    && e.Chapter.Status == ChapterStatus.HandedOffAndPublished && e.Chapter.PublishedAt <= now));
        }

        var total = await query.CountAsync(ct);
        var day = now.AddDays(-1);
        var week = now.AddDays(-7);
        var month = now.AddDays(-30);

        // Sắp xếp + phân trang trên entity TRƯỚC khi projection vào positional record:
        // EF Core không dịch được OrderBy theo member của record (LatestPublishedAt) sau khi đã Select.
        IOrderedQueryable<PanelForge.Domain.Entities.Content.Series> ordered = sort switch
        {
            PublicCatalogOptions.SortViews => query.OrderByDescending(s => _dbContext.ChapterViews.Count(v => v.SeriesId == s.Id)),
            PublicCatalogOptions.SortNewest => query.OrderByDescending(s => s.CreatedAt),
            _ => query.OrderByDescending(s => s.Chapters.Where(c => c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt <= now).Max(c => c.PublishedAt)),
        };
        var rows = await ordered
            .ThenBy(s => s.Title)
            .Skip(PaginationGuard.SafeSkip(pageIndex, pageSize))
            .Take(pageSize)
            .Select(s => new
            {
                Dto = new PublicSeriesDto(
                    s.Id,
                    s.Title,
                    s.Synopsis,
                    s.Genre,
                    s.Format,
                    s.ReadingDirection,
                    s.Workspace.Name,
                    s.Chapters.Count(c => c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt <= now),
                    s.Chapters.Where(c => c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt <= now).Max(c => c.PublishedAt),
                    null,
                    s.IsCompleted,
                    s.CreatedAt,
                    _dbContext.ChapterViews.Count(v => v.SeriesId == s.Id),
                    _dbContext.ChapterViews.Count(v => v.SeriesId == s.Id && v.ViewedAt >= day),
                    _dbContext.ChapterViews.Count(v => v.SeriesId == s.Id && v.ViewedAt >= week),
                    _dbContext.ChapterViews.Count(v => v.SeriesId == s.Id && v.ViewedAt >= month),
                    null,
                    ContentLanguages.Original,
                    s.ReaderLayout,
                    0,
                    0,
                    null,
                    _dbContext.Users.Where(u => u.Id == s.OriginAuthorUserId).Select(u => u.FullName).FirstOrDefault()),
                s.CoverImageSha256,
                s.OriginalLanguage,
                s.ReleaseScheduleJson
            })
            .ToListAsync(ct);

        // GAP-05: ngôn ngữ đã lên Catalog của từng Series trên trang (gốc trước, rồi các bản dịch).
        var seriesIds = rows.Select(r => r.Dto.Id).ToList();
        var translatedLanguages = (await _dbContext.ChapterEditions.AsNoTracking()
                .Where(e => seriesIds.Contains(e.Chapter.SeriesId) && !e.IsDeleted
                            && e.Status == EditionStatus.Published && (e.PublishedAt == null || e.PublishedAt <= now)
                            && e.Chapter.Status == ChapterStatus.HandedOffAndPublished && e.Chapter.PublishedAt <= now)
                .Select(e => new { e.Chapter.SeriesId, e.LanguageCode })
                .Distinct()
                .ToListAsync(ct))
            .ToLookup(x => x.SeriesId, x => x.LanguageCode);

        // TASK-41: sao trung bình cùng cách tính với trang chi tiết (đánh giá chưa xóa, làm tròn 2 chữ số).
        var ratings = await _dbContext.SeriesRatings.AsNoTracking()
            .Where(r => seriesIds.Contains(r.SeriesId) && !r.IsDeleted)
            .GroupBy(r => r.SeriesId)
            .Select(g => new { SeriesId = g.Key, Count = g.Count(), Avg = g.Average(r => (double)r.Stars) })
            .ToDictionaryAsync(x => x.SeriesId, ct);

        var localizedText = language is null
            ? new Dictionary<Guid, (string Title, string? Synopsis, string? CoverSha)>()
            : await PanelForge.Application.Features.Publisher.Localization.EditionLocalization
                .SeriesTextAsync(_dbContext, seriesIds, language, ct);

        var items = rows
            .Select(r =>
            {
                var text = localizedText.TryGetValue(r.Dto.Id, out var t) ? t : ((string Title, string? Synopsis, string? CoverSha)?)null;
                var original = ContentLanguages.Normalize(r.OriginalLanguage) ?? ContentLanguages.Original;
                var available = new[] { original }
                    .Concat(translatedLanguages[r.Dto.Id].Where(l => l != original).OrderBy(l => l))
                    .ToList();
                return r.Dto with
                {
                    Title = text?.Title ?? r.Dto.Title,
                    Synopsis = text is null ? r.Dto.Synopsis : text.Value.Synopsis,
                    CoverUrl = text?.CoverSha is { } locCover
                        ? GetPublicSeriesCoverQueryHandler.LocalizedCoverUrl(r.Dto.Id, language!, locCover)
                        : GetPublicSeriesCoverQueryHandler.CoverUrl(r.Dto.Id, r.CoverImageSha256),
                    AvailableLanguages = available,
                    OriginalLanguage = original,
                    RatingAverage = ratings.TryGetValue(r.Dto.Id, out var rating) ? Math.Round(rating.Avg, 2) : 0,
                    RatingCount = rating?.Count ?? 0,
                    ReleaseSchedule = ReleaseScheduleParser.Parse(r.ReleaseScheduleJson)
                };
            })
            .ToList();

        return Result<PagedResult<PublicSeriesDto>>.Success(new PagedResult<PublicSeriesDto>(
            items, total, pageIndex, pageSize, (int)Math.Ceiling(total / (double)pageSize)));
    }
}

// ─── Detail ───────────────────────────────────────────────────────────────────

/// <param name="Language">Bản ngôn ngữ đang chọn để tính giá / trạng thái mở khóa từng chương; null = bản gốc.</param>
public sealed record GetPublicSeriesDetailQuery(Guid SeriesId, string? Language = null) : IRequest<Result<PublicSeriesDetailDto>>;

public sealed class GetPublicSeriesDetailQueryHandler : IRequestHandler<GetPublicSeriesDetailQuery, Result<PublicSeriesDetailDto>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly ICurrentUserService _currentUser;

    public GetPublicSeriesDetailQueryHandler(IPanelForgeDbContext dbContext, ICurrentUserService currentUser)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
    }

    public async Task<Result<PublicSeriesDetailDto>> Handle(GetPublicSeriesDetailQuery q, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var series = await _dbContext.Series.AsNoTracking()
            .Where(s => s.Id == q.SeriesId)
            .Select(s => new
            {
                s.Id,
                s.Title,
                s.Synopsis,
                s.Genre,
                s.Format,
                s.ReadingDirection,
                s.ReaderLayout,
                s.WorkspaceId,
                s.OriginalLanguage,
                StudioName = s.Workspace.Name,
                s.CoverImageSha256,
                s.IsCompleted,
                s.CreatedAt,
                s.ReleaseScheduleJson,
                OriginAuthorName = _dbContext.Users.Where(u => u.Id == s.OriginAuthorUserId).Select(u => u.FullName).FirstOrDefault(),
                Chapters = s.Chapters
                    .Where(c => c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt <= now)
                    .OrderBy(c => c.ChapterNumber)
                    .Select(c => new
                    {
                        c.Id,
                        c.ChapterNumber,
                        c.Title,
                        c.PublishedAt,
                        c.CoverImageSha256
                    })
                    .ToList()
            })
            .FirstOrDefaultAsync(ct);

        // Series chưa có chương Published coi như không tồn tại với public (không lộ Series đang sản xuất)
        if (series is null || series.Chapters.Count == 0)
            return Result<PublicSeriesDetailDto>.Failure("Không tìm thấy Series đã phát hành.", ResultErrorCodes.NotFound);

        // Cùng quy tắc với API đọc chương (ChapterReadAccess): Publisher/Admin/thành viên Studio
        // hoặc đã mua đúng bản ngôn ngữ đang chọn (mua theo từng ngôn ngữ).
        var language = ContentLanguages.Normalize(q.Language) ?? ContentLanguages.Original;
        bool canReadAll = false;
        var owned = new HashSet<(Guid ChapterId, string Language)>();
        var currentUserId = _currentUser.UserId;
        if (currentUserId.HasValue)
        {
            canReadAll = await ChapterReadAccess.IsStaffAsync(_dbContext, currentUserId, series.WorkspaceId, ct);

            var rows = await _dbContext.ChapterEntitlements
                .Where(e => e.UserId == currentUserId.Value && !e.IsDeleted)
                .Select(e => new { e.ChapterId, e.Language })
                .ToListAsync(ct);
            owned = rows.Select(r => (r.ChapterId, r.Language)).ToHashSet();
        }

        // Bản ngôn ngữ đã phát hành của từng chương (bản dịch cần đủ ảnh mọi trang) và giá riêng theo ngôn ngữ.
        var chapterIds = series.Chapters.Select(c => c.Id).ToList();
        var originalLanguage = ContentLanguages.Normalize(series.OriginalLanguage) ?? ContentLanguages.Original;
        var pageCounts = await _dbContext.Pages.AsNoTracking()
            .Where(p => chapterIds.Contains(p.ChapterId))
            .GroupBy(p => p.ChapterId)
            .Select(g => new { ChapterId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ChapterId, x => x.Count, ct);
        var publishedEditions = await _dbContext.ChapterEditions.AsNoTracking()
            .Where(e => chapterIds.Contains(e.ChapterId) && e.Status == EditionStatus.Published && (e.PublishedAt == null || e.PublishedAt <= now) && !e.IsDeleted)
            .Select(e => new { e.ChapterId, e.LanguageCode })
            .ToListAsync(ct);
        // BR-33: loại/giá theo từng ấn bản ngôn ngữ.
        var terms = await ChapterReadAccess.EditionTermsAsync(_dbContext, chapterIds, ct);

        // GAP-03: tên / giới thiệu / tên chương theo ngôn ngữ đang chọn (fallback bản gốc).
        var seriesText = (await PanelForge.Application.Features.Publisher.Localization.EditionLocalization
            .SeriesTextAsync(_dbContext, [series.Id], language, ct)).GetValueOrDefault(series.Id);
        var chapterTitles = await PanelForge.Application.Features.Publisher.Localization.EditionLocalization
            .ChapterTitlesAsync(_dbContext, chapterIds, language, ct);

        var chapterDtos = series.Chapters.Select(c =>
        {
            var pageCount = pageCounts.GetValueOrDefault(c.Id);
            var langs = publishedEditions
                .Where(e => e.ChapterId == c.Id)
                .Select(e => e.LanguageCode)
                .Distinct()
                .ToList();
            if (langs.Count == 0)
            {
                langs.Add(originalLanguage);
            }

            var languageDtos = langs.Select(l =>
            {
                var t = ChapterReadAccess.TermsOf(terms, c.Id, l);
                return new PublicChapterLanguageDto(
                    l,
                    t.IsPaid ? t.PriceVnd : 0m,
                    !t.IsLocked || canReadAll || owned.Contains((c.Id, l)));
            }).ToList();

            var current = languageDtos.FirstOrDefault(l => l.Language == language) ?? languageDtos[0];
            var currentTerms = ChapterReadAccess.TermsOf(terms, c.Id, current.Language);
            return new PublicChapterDto(
                Id: c.Id,
                ChapterNumber: c.ChapterNumber,
                Title: chapterTitles.GetValueOrDefault(c.Id) ?? c.Title,
                PublishedAt: c.PublishedAt,
                CoverUrl: GetPublicChapterCoverQueryHandler.CoverUrl(c.Id, c.CoverImageSha256),
                IsLocked: currentTerms.IsLocked,
                PriceVnd: current.PriceVnd,
                IsUnlocked: current.IsUnlocked,
                IsFree: !currentTerms.IsLocked,
                Languages: languageDtos
            );
        }).ToList();

        var ratings = await _dbContext.SeriesRatings.AsNoTracking()
            .Where(r => r.SeriesId == series.Id && !r.IsDeleted)
            .GroupBy(r => 1)
            .Select(g => new { Count = g.Count(), Avg = g.Average(r => (double)r.Stars) })
            .FirstOrDefaultAsync(ct);
        int? myRating = currentUserId.HasValue
            ? await _dbContext.SeriesRatings.AsNoTracking()
                .Where(r => r.SeriesId == series.Id && r.UserId == currentUserId.Value && !r.IsDeleted)
                .Select(r => (int?)r.Stars)
                .FirstOrDefaultAsync(ct)
            : null;

        return Result<PublicSeriesDetailDto>.Success(new PublicSeriesDetailDto(
            series.Id,
            seriesText.Title ?? series.Title,
            seriesText.Title is null ? series.Synopsis : seriesText.Synopsis,
            series.Genre, series.Format, series.ReadingDirection,
            series.StudioName, chapterDtos,
            seriesText.CoverSha is { } locCover
                ? GetPublicSeriesCoverQueryHandler.LocalizedCoverUrl(series.Id, language, locCover)
                : GetPublicSeriesCoverQueryHandler.CoverUrl(series.Id, series.CoverImageSha256),
            series.IsCompleted,
            series.CreatedAt,
            await _dbContext.ChapterViews.CountAsync(v => v.SeriesId == series.Id, ct),
            RatingAverage: Math.Round(ratings?.Avg ?? 0, 2),
            RatingCount: ratings?.Count ?? 0,
            MyRating: myRating,
            Language: language,
            OriginalLanguage: originalLanguage,
            ReaderLayout: series.ReaderLayout,
            ReleaseSchedule: ReleaseScheduleParser.Parse(series.ReleaseScheduleJson),
            OriginAuthorName: series.OriginAuthorName));
    }
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Catalog;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Readership;

public sealed record RateChapterRequest(int Stars, string? Language = null);

public sealed record ChapterRatingSummaryDto(Guid ChapterId, double RatingAverage, int RatingCount, int? MyRating);

/// <summary>
/// RDR-04: độc giả đã đăng nhập đánh giá 1–5 sao cho chương đã phát hành (mỗi người một đánh giá, sửa được).
/// Ấn bản ngôn ngữ phải đang phát hành. Cập nhật luôn rating_score / total_ratings của ấn bản đó.
/// </summary>
public sealed record RateChapterCommand(Guid ChapterId, Guid UserId, int Stars, string? Language)
    : IRequest<Result<ChapterRatingSummaryDto>>;

public sealed class RateChapterCommandHandler : IRequestHandler<RateChapterCommand, Result<ChapterRatingSummaryDto>>
{
    private readonly IPanelForgeDbContext _db;

    public RateChapterCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<ChapterRatingSummaryDto>> Handle(RateChapterCommand cmd, CancellationToken ct)
    {
        if (cmd.Stars is < SeriesRating.MinStars or > SeriesRating.MaxStars)
            return Result<ChapterRatingSummaryDto>.Failure("Đánh giá phải từ 1 đến 5 sao.", ResultErrorCodes.Validation);
        var language = ContentLanguages.Normalize(cmd.Language);
        if (language is null)
            return Result<ChapterRatingSummaryDto>.Failure("Ngôn ngữ không được hỗ trợ.", ResultErrorCodes.Validation);

        var now = DateTime.UtcNow;
        var chapter = await _db.Chapters.AsNoTracking()
            .Where(c => c.Id == cmd.ChapterId && c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt <= now)
            .Select(c => new { c.Id, c.SeriesId })
            .FirstOrDefaultAsync(ct);
        if (chapter is null)
            return Result<ChapterRatingSummaryDto>.Failure("Không tìm thấy chương đã phát hành.", ResultErrorCodes.NotFound);
        if (!(await ChapterReadAccess.AvailableLanguagesAsync(_db, chapter.Id, ct, now)).Contains(language))
            return Result<ChapterRatingSummaryDto>.Failure(ChapterReadAccess.LanguageUnavailableMessage, ResultErrorCodes.EditionNotPublished);

        var rating = await _db.ChapterRatings.FirstOrDefaultAsync(r => r.ChapterId == chapter.Id && r.UserId == cmd.UserId, ct);
        var previousLanguage = rating?.Language;
        if (rating is null) _db.ChapterRatings.Add(ChapterRating.Create(chapter.Id, chapter.SeriesId, cmd.UserId, cmd.Stars, language));
        else rating.Update(cmd.Stars, language);
        await _db.SaveChangesAsync(ct);

        var targets = new List<(Guid, string)> { (chapter.Id, language) };
        if (previousLanguage is not null && previousLanguage != language) targets.Add((chapter.Id, previousLanguage));
        await ReadershipMetrics.RefreshAsync(_db, targets, ct);

        return Result<ChapterRatingSummaryDto>.Success(await ChapterRatingSummary.LoadAsync(_db, chapter.Id, cmd.UserId, ct));
    }
}

/// <summary>Điểm trung bình (mọi ngôn ngữ) + đánh giá của người đang xem (null nếu chưa đăng nhập / chưa đánh giá).</summary>
public sealed record GetChapterRatingQuery(Guid ChapterId, Guid? UserId) : IRequest<Result<ChapterRatingSummaryDto>>;

public sealed class GetChapterRatingQueryHandler : IRequestHandler<GetChapterRatingQuery, Result<ChapterRatingSummaryDto>>
{
    private readonly IPanelForgeDbContext _db;

    public GetChapterRatingQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<ChapterRatingSummaryDto>> Handle(GetChapterRatingQuery q, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var published = await _db.Chapters.AsNoTracking()
            .AnyAsync(c => c.Id == q.ChapterId && c.Status == ChapterStatus.HandedOffAndPublished && c.PublishedAt <= now, ct);
        if (!published)
            return Result<ChapterRatingSummaryDto>.Failure("Không tìm thấy chương đã phát hành.", ResultErrorCodes.NotFound);
        return Result<ChapterRatingSummaryDto>.Success(await ChapterRatingSummary.LoadAsync(_db, q.ChapterId, q.UserId, ct));
    }
}

internal static class ChapterRatingSummary
{
    public static async Task<ChapterRatingSummaryDto> LoadAsync(IPanelForgeDbContext db, Guid chapterId, Guid? userId, CancellationToken ct)
    {
        var rows = await db.ChapterRatings.AsNoTracking()
            .Where(r => r.ChapterId == chapterId && !r.IsDeleted)
            .Select(r => new { r.UserId, r.Stars })
            .ToListAsync(ct);
        int? mine = userId is { } id ? rows.FirstOrDefault(r => r.UserId == id)?.Stars : null;
        return new ChapterRatingSummaryDto(
            chapterId, rows.Count == 0 ? 0 : Math.Round(rows.Average(r => r.Stars), 2), rows.Count, mine);
    }
}

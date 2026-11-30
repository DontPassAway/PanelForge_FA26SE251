using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.CanvasElements.Common;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Queries.GetEditionPages;

/// <summary>
/// TASK-10.6: Lấy danh sách trạng thái từng trang của một ấn bản ngôn ngữ.
/// Cho phép Letterer và Editor theo dõi tiến độ dịch và duyệt cuốn chiếu theo từng trang.
/// </summary>
public sealed record GetEditionPagesQuery(
    Guid ChapterId,
    string LanguageCode,
    Guid UserId
) : IRequest<Result<List<PageTranslationStatusDto>>>;

public sealed class GetEditionPagesQueryHandler
    : IRequestHandler<GetEditionPagesQuery, Result<List<PageTranslationStatusDto>>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IPageRepository _pages;

    public GetEditionPagesQueryHandler(IPanelForgeDbContext db, IPageRepository pages)
    {
        _db = db;
        _pages = pages;
    }

    public async Task<Result<List<PageTranslationStatusDto>>> Handle(
        GetEditionPagesQuery q, CancellationToken ct)
    {
        var loaded = await EditionWorkGuard.LoadAsync(_db, q.ChapterId, q.LanguageCode, ct);
        if (!loaded.IsSuccess)
            return Result<List<PageTranslationStatusDto>>.Failure(loaded.ErrorMessage!, loaded.ErrorCode);

        var (chapter, _, normLang, edition) = loaded.Value!;

        var pages = await _db.Pages.AsNoTracking()
            .Where(p => p.ChapterId == q.ChapterId)
            .OrderBy(p => p.PageNumber)
            .ToListAsync(ct);

        var reviews = await _db.PageTranslationReviews
            .Include(r => r.SubmittedByUser)
            .Include(r => r.ReviewedByUser)
            .Where(r => r.EditionId == edition.Id)
            .ToDictionaryAsync(r => r.PageId, ct);

        var result = new List<PageTranslationStatusDto>();

        foreach (var p in pages)
        {
            var isGate2 = await EditionWorkGuard.IsPageGate2ApprovedAsync(_db, chapter, p.Id, ct);

            reviews.TryGetValue(p.Id, out var review);

            var pageAgg = await _pages.GetAsync(p.Id, ct);
            var translatedCount = 0;
            var totalCount = 0;
            var hasStale = false;
            var hasOverflow = false;

            if (pageAgg is not null)
            {
                var activeLayer = pageAgg.ActiveTranslationLayer(normLang);
                var originalTexts = pageAgg.Elements.Values
                    .Where(e => !e.IsRemoved && Page.TextElementTypes.Contains(e.ElementType))
                    .ToList();

                totalCount = originalTexts.Count > 0 ? originalTexts.Count : activeLayer.Count;
                translatedCount = activeLayer.Count(e => !string.IsNullOrWhiteSpace(e.Content));

                hasStale = activeLayer.Any(e =>
                    e.SourceElementId is { } sid
                    && (!pageAgg.Elements.TryGetValue(sid, out var source) || source.IsRemoved
                        || (source.RenderedText ?? source.Content) != e.SourceText));

                var warnings = EditionWorkGuard.LayerWarnings(pageAgg, normLang, chapter.Series.ReadingDirection);
                hasOverflow = warnings.Any(w => w.Code == LetteringWarningRules.TextOverflow);
            }

            var status = review?.Status ?? (translatedCount > 0 ? PageTranslationStatus.InProgress : PageTranslationStatus.NotStarted);

            result.Add(new PageTranslationStatusDto(
                PageId: p.Id,
                PageNumber: p.PageNumber,
                Status: status,
                SubmittedByUserId: review?.SubmittedByUserId,
                SubmittedByName: review?.SubmittedByUser?.FullName,
                SubmittedAt: review?.SubmittedAt,
                ReviewedByUserId: review?.ReviewedByUserId,
                ReviewedByName: review?.ReviewedByUser?.FullName,
                ReviewedAt: review?.ReviewedAt,
                ReviewNote: review?.ReviewNote,
                TranslatedBalloons: translatedCount,
                TotalBalloons: totalCount,
                IsGate2Approved: isGate2,
                HasStaleBalloons: hasStale,
                HasHardOverflow: hasOverflow
            ));
        }

        return Result<List<PageTranslationStatusDto>>.Success(result);
    }
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.CanvasElements.Common;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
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
        var chapter = await _db.Chapters.AsNoTracking().Include(c => c.Series).FirstOrDefaultAsync(c => c.Id == q.ChapterId, ct);
        if (chapter is null)
            return Result<List<PageTranslationStatusDto>>.Failure($"Chương {q.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);

        var normLang = ContentLanguages.Normalize(q.LanguageCode);
        if (string.IsNullOrWhiteSpace(q.LanguageCode) || normLang is null || !chapter.Series.ReleaseLanguages.Contains(normLang)
            || normLang.Equals(chapter.Series.OriginalLanguage, StringComparison.OrdinalIgnoreCase))
            return Result<List<PageTranslationStatusDto>>.Failure(
                $"Ngôn ngữ '{q.LanguageCode}' không hợp lệ: phải thuộc ReleaseLanguages và khác ngôn ngữ gốc ('{chapter.Series.OriginalLanguage}').",
                ResultErrorCodes.Validation);

        if (chapter.Status == ChapterStatus.PreProduction)
            return Result<List<PageTranslationStatusDto>>.Failure(
                "Chương gốc phải vào giai đoạn sản xuất (InProduction) hoặc đã duyệt thì mới làm ấn bản dịch (BR-34).",
                ResultErrorCodes.Conflict);

        var edition = await _db.ChapterEditions.AsNoTracking()
            .Include(e => e.AssigneeUser)
            .FirstOrDefaultAsync(e => e.ChapterId == q.ChapterId && e.LanguageCode == normLang, ct);

        if (edition is null || !edition.IsOpened)
            return Result<List<PageTranslationStatusDto>>.Failure(
                $"Ấn bản '{normLang}' chưa được Producer mở cho chương này.", ResultErrorCodes.Conflict);

        var pages = await _db.Pages.AsNoTracking()
            .Where(p => p.ChapterId == q.ChapterId)
            .OrderBy(p => p.PageNumber)
            .ToListAsync(ct);

        var pageIds = pages.Select(p => p.Id).ToList();

        var reviews = await _db.PageTranslationReviews.AsNoTracking()
            .Include(r => r.SubmittedByUser)
            .Include(r => r.ReviewedByUser)
            .Include(r => r.AssigneeUser)
            .Where(r => r.EditionId == edition.Id)
            .ToDictionaryAsync(r => r.PageId, ct);

        // N+1 fix: nạp batch Gate 2 và Page aggregates một lần cho toàn chương
        var gate2Map = await EditionWorkGuard.BatchCheckPageGate2Async(_db, chapter, pageIds, ct);
        var pageAggs = await _pages.GetManyAsync(pageIds, ct);
        var dialoguePages = await EditionWorkGuard.PagesWithScriptDialogueAsync(_db, chapter.Id, ct);

        var result = new List<PageTranslationStatusDto>();

        foreach (var p in pages)
        {
            var isGate2 = gate2Map.GetValueOrDefault(p.Id, false);
            reviews.TryGetValue(p.Id, out var review);
            pageAggs.TryGetValue(p.Id, out var pageAgg);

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
                if (activeLayer.Count > 0)
                {
                    translatedCount = activeLayer.Count(e => !string.IsNullOrWhiteSpace(e.Content));
                }
                else
                {
                    // Lớp ảo: đếm chữ dịch từ legacy texts nếu có
                    translatedCount = originalTexts.Count(e => e.Texts.TryGetValue(normLang, out var t) && !string.IsNullOrWhiteSpace(t));
                }

                hasStale = activeLayer.Any(e => EditionWorkGuard.IsSourceChanged(pageAgg, e));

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
                HasHardOverflow: hasOverflow,
                AssigneeUserId: review?.AssigneeUserId ?? edition.AssigneeUserId,
                AssigneeName: review?.AssigneeUserId is not null ? review.AssigneeUser?.FullName : edition.AssigneeUser?.FullName,
                IsLeadAssignee: review?.AssigneeUserId is null,
                HasMissingDialogueBalloons: pageAgg is not null
                    && EditionWorkGuard.IsMissingDialogueBalloons(pageAgg, dialoguePages.Contains(p.Id))
            ));
        }

        return Result<List<PageTranslationStatusDto>>.Success(result);
    }
}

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

        // N+1 fix: nạp StageTasks, Panels, Assignments một lần cho toàn chương
        var allTasks = await _db.StageTasks.AsNoTracking()
            .Where(t => t.ChapterId == chapter.Id && t.Status != StageTaskStatus.Cancelled)
            .ToListAsync(ct);
        var tasksByPage = allTasks.Where(t => t.PageId.HasValue).ToLookup(t => t.PageId!.Value);

        var pageIds = pages.Select(p => p.Id).ToList();
        var allPanels = await _db.Panels.AsNoTracking()
            .Where(p => pageIds.Contains(p.PageId))
            .Select(p => new { p.Id, p.PageId })
            .ToListAsync(ct);
        var panelToPage = allPanels.ToDictionary(p => p.Id, p => p.PageId);

        var allAssignments = await _db.Assignments.AsNoTracking()
            .Where(a => a.ChapterId == chapter.Id && a.CancelReason == null)
            .ToListAsync(ct);

        var assignmentsByPage = new Dictionary<Guid, List<Assignment>>();
        foreach (var p in pages)
        {
            assignmentsByPage[p.Id] = new List<Assignment>();
        }
        foreach (var a in allAssignments)
        {
            if (a.EntityType == WorkflowEntityType.Page && assignmentsByPage.TryGetValue(a.TargetEntityId, out var pageList))
            {
                pageList.Add(a);
            }
            else if (a.EntityType == WorkflowEntityType.Panel && panelToPage.TryGetValue(a.TargetEntityId, out var pgId) && assignmentsByPage.TryGetValue(pgId, out var panelPageList))
            {
                panelPageList.Add(a);
            }
        }

        var result = new List<PageTranslationStatusDto>();

        foreach (var p in pages)
        {
            var isGate2 = EditionWorkGuard.ComputeIsPageGate2Approved(
                chapter.Status, p.Id, tasksByPage[p.Id].ToList(), assignmentsByPage[p.Id]);

            reviews.TryGetValue(p.Id, out var review);

            var pageAgg = await _pages.GetAsync(p.Id, ct);
            if (isGate2 && pageAgg is not null)
            {
                await EditionWorkGuard.EnsurePageTranslationLayerAsync(_pages, pageAgg, normLang, q.UserId, ct);
            }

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
                HasHardOverflow: hasOverflow
            ));
        }

        return Result<List<PageTranslationStatusDto>>.Success(result);
    }
}

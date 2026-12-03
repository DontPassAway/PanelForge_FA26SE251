using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Queries.GetMyEditionTasks;

/// <summary>BR-34: các ấn bản dịch đã mở được giao cho người đang đăng nhập, chưa phát hành ("Việc dịch của tôi").</summary>
public sealed record GetMyEditionTasksQuery(Guid UserId) : IRequest<Result<IReadOnlyList<EditionTaskDto>>>;

public sealed class GetMyEditionTasksQueryHandler
    : IRequestHandler<GetMyEditionTasksQuery, Result<IReadOnlyList<EditionTaskDto>>>
{
    private readonly IPanelForgeDbContext _db;

    public GetMyEditionTasksQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<EditionTaskDto>>> Handle(GetMyEditionTasksQuery q, CancellationToken ct)
    {
        // Ấn bản người dùng phụ trách chính, hoặc được Producer chia ít nhất một trang.
        var rows = await (
            from e in _db.ChapterEditions.AsNoTracking()
            where e.OpenedAt != null && e.Status != EditionStatus.Published
                  && (e.AssigneeUserId == q.UserId
                      || _db.PageTranslationReviews.Any(r => r.EditionId == e.Id && r.AssigneeUserId == q.UserId))
            join c in _db.Chapters.AsNoTracking() on e.ChapterId equals c.Id
            join s in _db.Series.AsNoTracking() on c.SeriesId equals s.Id
            orderby e.OpenedAt descending
            select new { Edition = e, Chapter = c, Series = s }
        ).ToListAsync(ct);
        if (rows.Count == 0) return Result<IReadOnlyList<EditionTaskDto>>.Success([]);

        var editionIds = rows.Select(r => r.Edition.Id).ToList();
        var chapterIds = rows.Select(r => r.Chapter.Id).ToList();
        var pagesByChapter = (await _db.Pages.AsNoTracking()
                .Where(p => chapterIds.Contains(p.ChapterId))
                .Select(p => new { p.Id, p.ChapterId, p.PageNumber })
                .ToListAsync(ct))
            .ToLookup(p => p.ChapterId);
        var delegated = (await _db.PageTranslationReviews.AsNoTracking()
                .Where(r => editionIds.Contains(r.EditionId) && r.AssigneeUserId != null)
                .Select(r => new { r.EditionId, r.PageId, r.AssigneeUserId })
                .ToListAsync(ct))
            .ToLookup(r => r.EditionId);

        var tasks = rows.Select(row =>
        {
            var e = row.Edition;
            var assignedTo = delegated[e.Id].ToDictionary(r => r.PageId, r => r.AssigneeUserId);
            var pages = pagesByChapter[row.Chapter.Id].ToList();
            var mine = pages
                .Where(p => (assignedTo.GetValueOrDefault(p.Id) ?? e.AssigneeUserId) == q.UserId)
                .Select(p => p.PageNumber).OrderBy(n => n).ToList();
            return new EditionTaskDto(
                e.Id, row.Chapter.Id, row.Chapter.ChapterNumber, row.Chapter.Title, row.Series.Id, row.Series.Title,
                row.Series.WorkspaceId, e.LanguageCode, row.Series.OriginalLanguage, e.Status, e.OpenedAt,
                e.IsSourceOutdated, e.LastReviewComment, pages.Count, e.AssigneeUserId == q.UserId, mine, e.DueDate);
        }).ToList();

        return Result<IReadOnlyList<EditionTaskDto>>.Success(tasks);
    }
}

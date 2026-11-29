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
        var tasks = await (
            from e in _db.ChapterEditions.AsNoTracking()
            where e.AssigneeUserId == q.UserId && e.OpenedAt != null && e.Status != EditionStatus.Published
            join c in _db.Chapters.AsNoTracking() on e.ChapterId equals c.Id
            join s in _db.Series.AsNoTracking() on c.SeriesId equals s.Id
            orderby e.OpenedAt descending
            select new EditionTaskDto(
                e.Id, c.Id, c.ChapterNumber, c.Title, s.Id, s.Title, s.WorkspaceId, e.LanguageCode, s.OriginalLanguage,
                e.Status, e.OpenedAt, e.IsSourceOutdated, e.LastReviewComment,
                _db.Pages.Count(p => p.ChapterId == c.Id))
        ).ToListAsync(ct);

        return Result<IReadOnlyList<EditionTaskDto>>.Success(tasks);
    }
}

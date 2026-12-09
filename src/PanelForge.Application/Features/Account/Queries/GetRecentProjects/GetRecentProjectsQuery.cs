using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Account.Common;
using PanelForge.Application.Features.Series.Commands.SetSeriesCover;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Account.Queries.GetRecentProjects;

/// <summary>GET /api/account/projects/recent — Series tài khoản được xem, cập nhật gần nhất trước, xuyên Studio.</summary>
public sealed record GetRecentProjectsQuery(Guid UserId, int Limit = 6) : IRequest<Result<IReadOnlyList<RecentProjectDto>>>;

/// <param name="MyRole">Vai trò trong Series; Producer của Studio không được gán riêng thì là Producer.</param>
/// <param name="LastUpdatedAt">Lần sửa gần nhất của Series hoặc của một chương.</param>
public sealed record RecentProjectDto(
    Guid SeriesId, string Title, string? CoverUrl, Guid WorkspaceId, string WorkspaceName,
    bool IsCompleted, WorkspaceRole MyRole, int ChapterCount, DateTime LastUpdatedAt);

public sealed class GetRecentProjectsQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetRecentProjectsQuery, Result<IReadOnlyList<RecentProjectDto>>>
{
    public async Task<Result<IReadOnlyList<RecentProjectDto>>> Handle(GetRecentProjectsQuery query, CancellationToken ct)
    {
        var scope = await AccountScope.LoadAsync(db, query.UserId, ct);
        if (scope.Studios.Count == 0) return Result<IReadOnlyList<RecentProjectDto>>.Success([]);

        var rows = await scope.VisibleSeries(db, query.UserId)
            .Select(s => new
            {
                s.Id,
                s.Title,
                s.CoverImageSha256,
                s.WorkspaceId,
                s.IsCompleted,
                SeriesAt = s.UpdatedAt ?? s.CreatedAt,
                ChapterAt = s.Chapters.Max(c => (DateTime?)(c.UpdatedAt ?? c.CreatedAt)),
                ChapterCount = s.Chapters.Count,
                Role = s.Members.Where(m => m.UserId == query.UserId && !m.IsDeleted).Select(m => (WorkspaceRole?)m.Role).FirstOrDefault()
            })
            .OrderByDescending(s => s.ChapterAt > s.SeriesAt ? s.ChapterAt : s.SeriesAt).ThenBy(s => s.Id)
            .Take(Math.Clamp(query.Limit, 1, 50))
            .ToListAsync(ct);

        var names = scope.Studios.ToDictionary(s => s.Id, s => s.Name);
        return Result<IReadOnlyList<RecentProjectDto>>.Success(rows
            .Select(s => new RecentProjectDto(
                s.Id, s.Title, SetSeriesCoverCommandHandler.CoverUrl(s.Id, s.CoverImageSha256), s.WorkspaceId, names[s.WorkspaceId],
                s.IsCompleted, s.Role ?? WorkspaceRole.Producer, s.ChapterCount,
                s.ChapterAt > s.SeriesAt ? s.ChapterAt.Value : s.SeriesAt))
            .ToList());
    }
}

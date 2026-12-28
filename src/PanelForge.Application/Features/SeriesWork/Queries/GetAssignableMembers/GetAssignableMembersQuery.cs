using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.MemberWork.Common;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Application.Features.SeriesWork.Models;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Rules;

namespace PanelForge.Application.Features.SeriesWork.Queries.GetAssignableMembers;

/// <summary>
/// Plan 41 §3.4: thành viên Studio nhận được việc loại <paramref name="WorkType"/> ở Series (trừ Publisher), kèm lý do bị chặn để
/// dropdown giao việc làm mờ. Chỉ Producer/Owner gọi được.
/// </summary>
public sealed record GetAssignableMembersQuery(Guid UserId, Guid SeriesId, WorkType WorkType, Guid? ChapterId = null)
    : IRequest<Result<IReadOnlyList<AssignableMemberDto>>>;

public sealed class GetAssignableMembersQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<GetAssignableMembersQuery, Result<IReadOnlyList<AssignableMemberDto>>>
{
    public async Task<Result<IReadOnlyList<AssignableMemberDto>>> Handle(GetAssignableMembersQuery query, CancellationToken ct)
    {
        var workspaceId = await auth.GetWorkspaceIdOfSeriesAsync(query.SeriesId, ct);
        if (workspaceId is null)
            return Result<IReadOnlyList<AssignableMemberDto>>.Failure("Series không tồn tại.", ResultErrorCodes.NotFound);
        if (!await auth.IsOwnerOrProducerAsync(query.UserId, workspaceId.Value, ct))
            return Result<IReadOnlyList<AssignableMemberDto>>.Failure("Chỉ Producer của Studio mới phân việc trong Series.", ResultErrorCodes.Forbidden);

        var ids = await SeriesCapabilities.AssignableUserIdsAsync(db, workspaceId.Value, ct);
        var users = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.AvatarUrl }).ToListAsync(ct);
        var series = db.Series.Where(s => s.Id == query.SeriesId);

        var result = new List<AssignableMemberDto>(users.Count);
        foreach (var user in users.OrderBy(u => u.FullName))
        {
            var held = await SeriesCapabilities.HeldWorkTypesAsync(db, query.SeriesId, user.Id, ct);
            var (everReviewed, chapterScoped) = await WorkConflictValidator.ReviewHistoryAsync(db, query.SeriesId, user.Id, query.ChapterId, ct);
            var reason = WorkConflictRules.Check(held, everReviewed, query.WorkType, chapterScoped);
            var open = (await MemberWorkItems.HeldAsync(db, series, user.Id, ct)).Count;
            result.Add(new AssignableMemberDto(user.Id, user.FullName, user.AvatarUrl,
                held.OrderBy(t => t).ToList(), open, reason is null, reason));
        }
        return Result<IReadOnlyList<AssignableMemberDto>>.Success(result);
    }
}

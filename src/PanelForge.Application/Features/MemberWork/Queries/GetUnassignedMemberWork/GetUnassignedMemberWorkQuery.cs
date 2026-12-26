using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.MemberWork.Common;
using PanelForge.Application.Features.MemberWork.Models;

namespace PanelForge.Application.Features.MemberWork.Queries.GetUnassignedMemberWork;

/// <summary>Card "Việc chưa giao" của dashboard Producer: mỗi người đã rời một dòng (spec V3 §12.1).</summary>
public sealed record GetUnassignedMemberWorkQuery(Guid ActorId, Guid WorkspaceId) : IRequest<Result<IReadOnlyList<UnassignedMemberWorkDto>>>;

public sealed class GetUnassignedMemberWorkQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService authorization)
    : IRequestHandler<GetUnassignedMemberWorkQuery, Result<IReadOnlyList<UnassignedMemberWorkDto>>>
{
    public async Task<Result<IReadOnlyList<UnassignedMemberWorkDto>>> Handle(GetUnassignedMemberWorkQuery query, CancellationToken ct)
    {
        if (!await authorization.IsOwnerOrProducerAsync(query.ActorId, query.WorkspaceId, ct))
            return Result<IReadOnlyList<UnassignedMemberWorkDto>>.Failure("Chỉ Producer xem được việc chưa giao.", ResultErrorCodes.Forbidden);

        var left = await MemberWorkItems.LeftAsync(db, query.WorkspaceId, null, ct);
        var ids = left.Select(i => i.HolderUserId).Distinct().ToList();
        var names = await db.Users.Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return Result<IReadOnlyList<UnassignedMemberWorkDto>>.Success(left.GroupBy(i => i.HolderUserId)
            .Select(g => new UnassignedMemberWorkDto(g.Key, names.GetValueOrDefault(g.Key, ""), MemberWorkCountsDto.From(g.ToList())))
            .OrderByDescending(r => r.Counts.Total).ThenBy(r => r.FullName).ToList());
    }
}

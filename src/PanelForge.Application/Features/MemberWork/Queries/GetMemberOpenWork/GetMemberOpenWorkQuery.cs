using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.MemberWork.Common;
using PanelForge.Application.Features.MemberWork.Models;

namespace PanelForge.Application.Features.MemberWork.Queries.GetMemberOpenWork;

/// <summary>
/// Việc chưa xong của một người (spec V3 §12.1): trước khi gỡ là việc họ đang giữ, sau khi gỡ là việc chưa giao họ để lại.
/// </summary>
/// <param name="WorkspaceId">null = lấy theo <paramref name="SeriesId"/>.</param>
public sealed record GetMemberOpenWorkQuery(Guid ActorId, Guid? WorkspaceId, Guid UserId, Guid? SeriesId = null)
    : IRequest<Result<MemberOpenWorkDto>>;

public sealed class GetMemberOpenWorkQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService authorization)
    : IRequestHandler<GetMemberOpenWorkQuery, Result<MemberOpenWorkDto>>
{
    public async Task<Result<MemberOpenWorkDto>> Handle(GetMemberOpenWorkQuery query, CancellationToken ct)
    {
        var workspaceId = query.WorkspaceId ?? await db.Series.Where(s => s.Id == query.SeriesId)
            .Select(s => (Guid?)s.WorkspaceId).FirstOrDefaultAsync(ct);
        if (workspaceId is not { } studio)
            return Result<MemberOpenWorkDto>.Failure("Series không tồn tại.", ResultErrorCodes.NotFound);
        if (!await authorization.IsOwnerOrProducerAsync(query.ActorId, studio, ct))
            return Result<MemberOpenWorkDto>.Failure("Chỉ Producer xem được việc của thành viên.", ResultErrorCodes.Forbidden);

        var held = await MemberWorkItems.HeldAsync(db, MemberWorkItems.SeriesOf(db, studio, query.SeriesId), query.UserId, ct);
        var left = await MemberWorkItems.LeftAsync(db, studio, query.UserId, ct, query.SeriesId);
        var items = held.Concat(left).DistinctBy(i => (i.ItemType, i.ItemId))
            .OrderBy(i => i.SeriesTitle).ThenBy(i => i.ChapterNumber).ThenBy(i => i.PageNumber).ToList();

        // Người ngoài Studio thì báo không tìm thấy, không để lộ tên
        if (items.Count == 0 && !await IsKnownInStudioAsync(studio, query.UserId, ct))
            return Result<MemberOpenWorkDto>.Failure("Không tìm thấy thành viên này trong Studio.", ResultErrorCodes.NotFound);

        IReadOnlyList<MemberWorkItemDto> Of(params MemberWorkItemType[] types) => items.Where(i => types.Contains(i.ItemType)).ToList();
        return Result<MemberOpenWorkDto>.Success(new MemberOpenWorkDto(
            query.UserId, await MemberWorkRelease.NameAsync(db, query.UserId, ct), left.Count > 0, MemberWorkCountsDto.From(items),
            Of(MemberWorkItemType.StageTask), Of(MemberWorkItemType.ChangeRequest),
            Of(MemberWorkItemType.Edition, MemberWorkItemType.TranslationPage),
            Of(MemberWorkItemType.BibleEntry, MemberWorkItemType.BibleRevision)));
    }

    // Người đã rời mà việc đã giao hết vẫn xem được danh sách rỗng
    private async Task<bool> IsKnownInStudioAsync(Guid workspaceId, Guid userId, CancellationToken ct)
    {
        var id = userId.ToString();
        return await authorization.IsMemberAsync(userId, workspaceId, ct)
               || await db.AuditLogs.AnyAsync(a => a.WorkspaceId == workspaceId && a.EntityId == id && a.Action == MemberWorkItems.ReleasedAction, ct);
    }
}

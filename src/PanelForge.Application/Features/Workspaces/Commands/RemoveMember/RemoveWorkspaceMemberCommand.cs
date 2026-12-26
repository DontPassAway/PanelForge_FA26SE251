using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.MemberWork.Common;
using PanelForge.Application.Features.MemberWork.Models;

namespace PanelForge.Application.Features.Workspaces.Commands.RemoveMember;

/// <summary>
/// DELETE /api/workspaces/{id}/members/{userId} — Owner / Producer xóa thành viên,
/// hoặc thành viên tự rời Studio. Không xóa được Owner. Không chặn vì còn việc: việc được chọn người thì giao lại trong cùng
/// transaction, phần còn lại về chưa giao và báo Producer (UHC-07, UHC-P3).
/// </summary>
public sealed record RemoveWorkspaceMemberCommand(
    Guid ActorId, Guid WorkspaceId, Guid TargetUserId, IReadOnlyList<MemberWorkReassignment>? Reassignments = null)
    : IRequest<Result<MemberWorkResultDto>>;

public sealed class RemoveWorkspaceMemberCommandHandler : IRequestHandler<RemoveWorkspaceMemberCommand, Result<MemberWorkResultDto>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IWorkspaceAuthorizationService _authorizationService;
    private readonly IUnitOfWork _unitOfWork;

    public RemoveWorkspaceMemberCommandHandler(
        IPanelForgeDbContext dbContext, IWorkspaceAuthorizationService authorizationService, IUnitOfWork unitOfWork)
    {
        _dbContext = dbContext;
        _authorizationService = authorizationService;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<MemberWorkResultDto>> Handle(RemoveWorkspaceMemberCommand command, CancellationToken cancellationToken)
    {
        var workspace = await _dbContext.StudioWorkspaces
            .FirstOrDefaultAsync(w => w.Id == command.WorkspaceId, cancellationToken);
        if (workspace is null)
            return Result<MemberWorkResultDto>.Failure("Workspace không tồn tại.", ResultErrorCodes.NotFound);

        if (command.TargetUserId == workspace.OwnerId)
            return Result<MemberWorkResultDto>.Failure("Không thể xóa Chủ sở hữu (Owner) khỏi Workspace.");

        var isSelfLeaving = command.ActorId == command.TargetUserId;
        if (!isSelfLeaving
            && !await _authorizationService.IsOwnerOrProducerAsync(command.ActorId, command.WorkspaceId, cancellationToken))
            return Result<MemberWorkResultDto>.Failure("Bạn không có quyền xóa thành viên này khỏi Workspace.", ResultErrorCodes.Forbidden);

        var reassignments = command.Reassignments ?? [];
        if (isSelfLeaving && reassignments.Count > 0)
            return Result<MemberWorkResultDto>.Failure("Tự rời Studio thì không giao lại việc được; Producer sẽ giao phần việc còn lại.", ResultErrorCodes.Forbidden);

        var member = await _dbContext.WorkspaceMembers
            .FirstOrDefaultAsync(m => m.WorkspaceId == command.WorkspaceId && m.UserId == command.TargetUserId, cancellationToken);
        if (member is null)
            return Result<MemberWorkResultDto>.Failure("Thành viên không tồn tại trong Workspace này.", ResultErrorCodes.NotFound);

        return await MemberWorkReassigner.RunAsync(_unitOfWork, async ct =>
        {
            var series = MemberWorkItems.SeriesOf(_dbContext, command.WorkspaceId);
            var owned = reassignments.Count == 0 ? [] : await MemberWorkItems.HeldAsync(_dbContext, series, command.TargetUserId, ct);

            _dbContext.WorkspaceMembers.Remove(member);
            // Plan 41: kết thúc mọi khe việc của người này trong Studio; dòng vẫn giữ (dòng Review là dấu đã từng Duyệt, Q-8)
            foreach (var slot in await _dbContext.SeriesWorkSlots
                         .Where(s => series.Any(x => x.Id == s.SeriesId) && s.UserId == command.TargetUserId && s.EndedAt == null)
                         .ToListAsync(ct))
                slot.End();
            await _dbContext.SaveChangesAsync(ct);

            await MemberWorkReassigner.ApplyAsync(
                _dbContext, command.WorkspaceId, command.TargetUserId, command.ActorId, reassignments, owned, ct);
            var unassigned = await MemberWorkRelease.ReleaseAsync(
                _dbContext, command.WorkspaceId, command.TargetUserId, command.ActorId, null, reassignments.Count, ct);
            await _dbContext.SaveChangesAsync(ct);
            return new MemberWorkResultDto(reassignments.Count, unassigned);
        }, cancellationToken);
    }
}

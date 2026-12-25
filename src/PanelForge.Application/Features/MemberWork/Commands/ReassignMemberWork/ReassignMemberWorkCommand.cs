using MediatR;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.MemberWork.Common;
using PanelForge.Application.Features.MemberWork.Models;

namespace PanelForge.Application.Features.MemberWork.Commands.ReassignMemberWork;

/// <summary>Giao việc còn lại của người đã rời từ card "Việc chưa giao" (spec V3 §12.1). Tất cả hoặc không.</summary>
public sealed record ReassignMemberWorkCommand(
    Guid ActorId, Guid WorkspaceId, Guid UserId, IReadOnlyList<MemberWorkReassignment> Reassignments)
    : IRequest<Result<MemberWorkResultDto>>;

public sealed class ReassignMemberWorkCommandHandler(
    IPanelForgeDbContext db, IWorkspaceAuthorizationService authorization, IUnitOfWork unitOfWork)
    : IRequestHandler<ReassignMemberWorkCommand, Result<MemberWorkResultDto>>
{
    public async Task<Result<MemberWorkResultDto>> Handle(ReassignMemberWorkCommand cmd, CancellationToken ct)
    {
        if (!await authorization.IsOwnerOrProducerAsync(cmd.ActorId, cmd.WorkspaceId, ct))
            return Result<MemberWorkResultDto>.Failure("Chỉ Producer giao lại được việc của người đã rời.", ResultErrorCodes.Forbidden);
        if (cmd.Reassignments.Count == 0)
            return Result<MemberWorkResultDto>.Failure("Danh sách giao lại trống.", ResultErrorCodes.Validation);

        return await MemberWorkReassigner.RunAsync(unitOfWork, async token =>
        {
            var left = await MemberWorkItems.LeftAsync(db, cmd.WorkspaceId, cmd.UserId, token);
            await MemberWorkReassigner.ApplyAsync(db, cmd.WorkspaceId, cmd.UserId, cmd.ActorId, cmd.Reassignments, left, token);
            var remaining = await MemberWorkItems.LeftAsync(db, cmd.WorkspaceId, cmd.UserId, token);
            return new MemberWorkResultDto(cmd.Reassignments.Count, remaining.Count);
        }, ct);
    }
}

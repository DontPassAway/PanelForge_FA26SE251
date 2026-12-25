using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.MemberWork.Common;
using PanelForge.Application.Features.MemberWork.Models;

namespace PanelForge.Application.Features.SeriesMembers.Commands.RemoveSeriesMember;

/// <summary>
/// DELETE /api/series/{seriesId}/members/{userId} — Xóa nhân sự khỏi Series. Không chặn vì còn việc: việc được chọn người
/// thì giao lại trong cùng transaction, phần còn lại về chưa giao và báo Producer (UHC-07, UHC-P1/P3).
/// </summary>
public sealed record RemoveSeriesMemberCommand(
    Guid ActorId,
    Guid SeriesId,
    Guid TargetUserId,
    IReadOnlyList<MemberWorkReassignment>? Reassignments = null) : IRequest<Result<MemberWorkResultDto>>;

public sealed class RemoveSeriesMemberCommandHandler
    : IRequestHandler<RemoveSeriesMemberCommand, Result<MemberWorkResultDto>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IWorkspaceAuthorizationService _authorizationService;
    private readonly IUnitOfWork _unitOfWork;

    public RemoveSeriesMemberCommandHandler(
        IPanelForgeDbContext dbContext,
        IWorkspaceAuthorizationService authorizationService,
        IUnitOfWork unitOfWork)
    {
        _dbContext = dbContext;
        _authorizationService = authorizationService;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<MemberWorkResultDto>> Handle(
        RemoveSeriesMemberCommand command,
        CancellationToken cancellationToken)
    {
        var series = await _dbContext.Series
            .FirstOrDefaultAsync(s => s.Id == command.SeriesId, cancellationToken);

        if (series is null)
            return Result<MemberWorkResultDto>.Failure("Series không tồn tại.", ResultErrorCodes.NotFound);

        // Chỉ Owner hoặc Producer của Workspace mới có quyền xóa nhân sự
        if (!await _authorizationService.IsOwnerOrProducerAsync(command.ActorId, series.WorkspaceId, cancellationToken))
            return Result<MemberWorkResultDto>.Failure(
                "Chỉ Chủ sở hữu (Owner) hoặc Quản lý sản xuất (Producer) mới có quyền xóa nhân sự khỏi dự án.",
                ResultErrorCodes.Forbidden);

        // Producer hoặc Owner của Workspace luôn mặc định quản trị tất cả các Series trong Workspace
        var isTargetProducerOrOwner = await _authorizationService.IsOwnerOrProducerAsync(command.TargetUserId, series.WorkspaceId, cancellationToken);

        if (isTargetProducerOrOwner)
        {
            return Result<MemberWorkResultDto>.Failure(
                "Producer và Owner của Workspace luôn mặc định là thành viên quản trị Series và không thể bị xóa khỏi bộ truyện.",
                ResultErrorCodes.Conflict);
        }

        var member = await _dbContext.SeriesMembers
            .FirstOrDefaultAsync(sm => sm.SeriesId == command.SeriesId && sm.UserId == command.TargetUserId, cancellationToken);

        if (member is null)
            return Result<MemberWorkResultDto>.Failure("Thành viên này không có trong đội ngũ của Series.", ResultErrorCodes.NotFound);

        var reassignments = command.Reassignments ?? [];
        return await MemberWorkReassigner.RunAsync(_unitOfWork, async ct =>
        {
            var owned = reassignments.Count == 0 ? [] : await MemberWorkItems.HeldAsync(
                _dbContext, MemberWorkItems.SeriesOf(_dbContext, series.WorkspaceId, series.Id), command.TargetUserId, ct);
            _dbContext.SeriesMembers.Remove(member);
            await _dbContext.SaveChangesAsync(ct);

            await MemberWorkReassigner.ApplyAsync(
                _dbContext, series.WorkspaceId, command.TargetUserId, command.ActorId, reassignments, owned, ct);
            var unassigned = await MemberWorkRelease.ReleaseAsync(
                _dbContext, series.WorkspaceId, command.TargetUserId, command.ActorId, series.Id, reassignments.Count, ct);
            await _dbContext.SaveChangesAsync(ct);
            return new MemberWorkResultDto(reassignments.Count, unassigned);
        }, cancellationToken);
    }
}

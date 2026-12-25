using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Admin.Common;
using PanelForge.Application.Features.Admin.Models;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.MemberWork.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Admin.Commands.DeactivateUser;

/// <summary>
/// DELETE /api/admin/users/{id} — vô hiệu hóa tài khoản (không xóa dữ liệu). Ở mỗi Studio của người này, việc dở được trả về
/// chưa giao và báo Producer như khi gỡ thành viên (UHC-P4); tư cách thành viên giữ nguyên để bật lại được.
/// </summary>
public sealed record DeactivateUserCommand(Guid UserId, Guid? ActorId = null) : IRequest<Result<AdminUserStatusDto>>;

public sealed class DeactivateUserCommandHandler
    : IRequestHandler<DeactivateUserCommand, Result<AdminUserStatusDto>>
{
    private readonly IPanelForgeDbContext _dbContext;

    public DeactivateUserCommandHandler(IPanelForgeDbContext dbContext) => _dbContext = dbContext;

    public async Task<Result<AdminUserStatusDto>> Handle(
        DeactivateUserCommand command,
        CancellationToken cancellationToken)
    {
        var user = await _dbContext.Users.FirstOrDefaultAsync(u => u.Id == command.UserId, cancellationToken);
        if (user is null)
            return Result<AdminUserStatusDto>.Failure("Không tìm thấy người dùng.", ResultErrorCodes.NotFound);

        if (await LastAdminGuard.IsLastActiveAdminAsync(_dbContext, user, cancellationToken))
            return Result<AdminUserStatusDto>.Failure(LastAdminGuard.ConflictMessage, ResultErrorCodes.Conflict);

        if (user.IsActive)
        {
            var workspaceIds = await _dbContext.StudioWorkspaces
                .Where(w => w.OwnerId == user.Id || _dbContext.WorkspaceMembers.Any(m =>
                    m.WorkspaceId == w.Id && m.UserId == user.Id && m.Status == WorkspaceMemberStatus.Active))
                .Select(w => w.Id).ToListAsync(cancellationToken);
            foreach (var workspaceId in workspaceIds)
                await MemberWorkRelease.ReleaseAsync(_dbContext, workspaceId, user.Id, command.ActorId, null, 0, cancellationToken);
        }

        user.Deactivate();
        await _dbContext.SaveChangesAsync(cancellationToken);

        return Result<AdminUserStatusDto>.Success(new AdminUserStatusDto(user.Id, user.Email, user.IsActive));
    }
}

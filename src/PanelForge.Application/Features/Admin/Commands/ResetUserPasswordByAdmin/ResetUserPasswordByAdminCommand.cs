using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Admin.Models;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Auth.Common;
using PanelForge.Domain.Entities.Audit;

namespace PanelForge.Application.Features.Admin.Commands.ResetUserPasswordByAdmin;

/// <summary>
/// POST /api/admin/users/{id}/reset-password — Administrator đặt lại mật khẩu. Như khi người dùng tự đặt lại: mọi phiên và
/// thiết bị tin cậy hết hiệu lực, để người đang giữ mật khẩu cũ không dùng tiếp được.
/// </summary>
public sealed record ResetUserPasswordByAdminCommand(Guid UserId, string NewPassword, Guid? AdminUserId = null)
    : IRequest<Result<AdminUserStatusDto>>, ITransactionalCommand;

public sealed class ResetUserPasswordByAdminCommandHandler
    : IRequestHandler<ResetUserPasswordByAdminCommand, Result<AdminUserStatusDto>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IPasswordHasher _passwordHasher;

    public ResetUserPasswordByAdminCommandHandler(IPanelForgeDbContext dbContext, IPasswordHasher passwordHasher)
    {
        _dbContext = dbContext;
        _passwordHasher = passwordHasher;
    }

    public async Task<Result<AdminUserStatusDto>> Handle(
        ResetUserPasswordByAdminCommand command,
        CancellationToken cancellationToken)
    {
        var user = await _dbContext.Users.FirstOrDefaultAsync(u => u.Id == command.UserId, cancellationToken);
        if (user is null)
            return Result<AdminUserStatusDto>.Failure("Không tìm thấy người dùng.", ResultErrorCodes.NotFound);

        user.ResetPassword(_passwordHasher.HashPassword(command.NewPassword));
        await RefreshTokenRevocation.RevokeAllAsync(_dbContext, user.Id, cancellationToken, reason: "Admin đặt lại mật khẩu");
        var trustedDevices = await _dbContext.UserRememberedDevices.Where(d => d.UserId == user.Id).ToListAsync(cancellationToken);
        foreach (var device in trustedDevices)
            _dbContext.UserRememberedDevices.Remove(device);
        _dbContext.AuditLogs.Add(AuditLog.Create(
            action: SecurityAudit.PasswordResetByAdmin, entityName: "User", entityId: user.Id.ToString(),
            userId: command.AdminUserId, details: $"Admin đặt lại mật khẩu của {user.Email}."));
        await _dbContext.SaveChangesAsync(cancellationToken);

        return Result<AdminUserStatusDto>.Success(new AdminUserStatusDto(user.Id, user.Email, user.IsActive));
    }
}

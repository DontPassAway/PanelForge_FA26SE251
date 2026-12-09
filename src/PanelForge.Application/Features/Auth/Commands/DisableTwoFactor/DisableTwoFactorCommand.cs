using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Auth.Common;

namespace PanelForge.Application.Features.Auth.Commands.DisableTwoFactor;

/// <summary>
/// POST /api/auth/disable-2fa — tắt 2FA. Phải chứng minh cả hai yếu tố: mã Authenticator hiện tại và
/// mật khẩu (nếu tài khoản có mật khẩu). Tắt xong thì xoá khoá bí mật và mọi thiết bị tin cậy.
/// </summary>
public sealed record DisableTwoFactorCommand(
    Guid UserId, string Code, string? CurrentPassword, string? IpAddress = null, string? UserAgent = null) : IRequest<Result<bool>>;

public sealed class DisableTwoFactorCommandHandler : IRequestHandler<DisableTwoFactorCommand, Result<bool>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ITotpService _totpService;

    public DisableTwoFactorCommandHandler(
        IPanelForgeDbContext dbContext, IPasswordHasher passwordHasher, ITotpService totpService)
    {
        _dbContext = dbContext;
        _passwordHasher = passwordHasher;
        _totpService = totpService;
    }

    public async Task<Result<bool>> Handle(DisableTwoFactorCommand command, CancellationToken cancellationToken)
    {
        var user = await _dbContext.Users.FirstOrDefaultAsync(u => u.Id == command.UserId, cancellationToken);
        if (user is null || !user.IsActive)
            return Unauthorized("Người dùng không tồn tại hoặc đã bị vô hiệu hóa.");

        if (!user.TwoFactorEnabled || string.IsNullOrEmpty(user.TwoFactorSecret))
            return Result<bool>.Failure("Tài khoản chưa bật 2FA.");

        if (!string.IsNullOrEmpty(user.PasswordHash)
            && (string.IsNullOrEmpty(command.CurrentPassword)
                || !_passwordHasher.VerifyPassword(command.CurrentPassword, user.PasswordHash)))
            return Unauthorized("Mật khẩu hiện tại không chính xác.");

        if (await SecurityAudit.IsTwoFactorBlockedAsync(_dbContext, user.Id, cancellationToken))
            return Unauthorized("Nhập sai mã xác thực quá nhiều lần. Vui lòng thử lại sau 15 phút.");

        // Mất điện thoại vẫn tắt được 2FA bằng mật khẩu + một mã khôi phục
        if (SecondFactor.Verify(user, _totpService, command.Code)
            is SecondFactor.Outcome.Invalid or SecondFactor.Outcome.AlreadyUsed)
        {
            _dbContext.AuditLogs.Add(SecurityAudit.Event(
                SecurityAudit.TwoFactorFailed, user, "Tắt 2FA thất bại: sai mã xác thực 2 lớp.", command.IpAddress, command.UserAgent,
                LoginMethod.TwoFactor, LoginFailureReason.InvalidTwoFactorCode));
            await _dbContext.SaveChangesAsync(cancellationToken);
            return Unauthorized("Mã xác thực 2FA hoặc mã khôi phục không chính xác, đã hết hạn hoặc đã được dùng.");
        }

        user.DisableTwoFactor();
        _dbContext.AuditLogs.Add(SecurityAudit.Event(
            SecurityAudit.TwoFactorDisabled, user, "Tắt bảo mật 2 lớp.", command.IpAddress, command.UserAgent));

        var devices = await _dbContext.UserRememberedDevices
            .Where(d => d.UserId == user.Id)
            .ToListAsync(cancellationToken);
        foreach (var device in devices)
            _dbContext.UserRememberedDevices.Remove(device);

        await _dbContext.SaveChangesAsync(cancellationToken);
        return Result<bool>.Success(true);
    }

    private static Result<bool> Unauthorized(string message)
        => Result<bool>.Failure(message, ResultErrorCodes.Unauthorized);
}

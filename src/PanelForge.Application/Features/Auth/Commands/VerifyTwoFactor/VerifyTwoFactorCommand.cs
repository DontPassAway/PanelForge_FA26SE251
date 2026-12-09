using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Auth.Models;
using PanelForge.Application.Features.Auth.Common;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Identity;

namespace PanelForge.Application.Features.Auth.Commands.VerifyTwoFactor;

/// <summary>
/// POST /api/auth/verify-2fa, hai trường hợp:
///   - CurrentUserId có giá trị: người dùng đã đăng nhập xác nhận mã để BẬT 2FA.
///   - CurrentUserId null: bước thử thách 2FA khi đăng nhập (theo Email), thành công thì phát JWT
///     và (tuỳ chọn) ghi nhớ thiết bị 30 ngày.
/// </summary>
public sealed record VerifyTwoFactorCommand(
    Guid? CurrentUserId,
    string Code,
    string? Email,
    bool RememberDevice,
    string? DeviceName,
    string? IpAddress = null,
    string? UserAgent = null,
    string? ChallengeEmail = null) : IRequest<Result<AuthResponse>>;

public sealed class VerifyTwoFactorCommandHandler : IRequestHandler<VerifyTwoFactorCommand, Result<AuthResponse>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly ITotpService _totpService;
    private readonly IJwtTokenGenerator _jwtTokenGenerator;

    public VerifyTwoFactorCommandHandler(
        IPanelForgeDbContext dbContext,
        ITotpService totpService,
        IJwtTokenGenerator jwtTokenGenerator)
    {
        _dbContext = dbContext;
        _totpService = totpService;
        _jwtTokenGenerator = jwtTokenGenerator;
    }

    public Task<Result<AuthResponse>> Handle(VerifyTwoFactorCommand command, CancellationToken cancellationToken)
    {
        // Thử thách đăng nhập đang mở (đã qua bước mật khẩu) được ưu tiên, kể cả khi trình duyệt còn cookie của phiên khác.
        if (!string.IsNullOrWhiteSpace(command.ChallengeEmail))
            return CompleteLoginChallengeAsync(command, cancellationToken);

        return command.CurrentUserId.HasValue
            ? ConfirmSetupAsync(command.CurrentUserId.Value, command, cancellationToken)
            : Task.FromResult(Unauthorized("Phiên xác thực 2FA đã hết hạn hoặc chưa qua bước đăng nhập. Vui lòng đăng nhập lại."));
    }

    private async Task<Result<AuthResponse>> ConfirmSetupAsync(Guid userId, VerifyTwoFactorCommand command, CancellationToken cancellationToken)
    {
        var user = await _dbContext.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null || !user.IsActive)
            return Unauthorized("Người dùng không tồn tại hoặc đã bị vô hiệu hóa.");

        if (string.IsNullOrEmpty(user.TwoFactorSecret))
            return Result<AuthResponse>.Failure("Chưa khởi tạo khóa bảo mật 2FA. Vui lòng gọi enable-2fa trước.");

        if (await SecurityAudit.IsTwoFactorBlockedAsync(_dbContext, user.Id, cancellationToken))
            return Unauthorized("Nhập sai mã xác thực quá nhiều lần. Vui lòng thử lại sau 15 phút.");

        if (_totpService.MatchTimeStep(user.TwoFactorSecret, command.Code) is not { } step)
        {
            _dbContext.AuditLogs.Add(SecurityAudit.Event(
                SecurityAudit.TwoFactorFailed, user, "Kích hoạt 2FA thất bại: sai mã xác thực 2 lớp.", command.IpAddress, command.UserAgent,
                LoginMethod.TwoFactor, LoginFailureReason.InvalidTwoFactorCode));
            await _dbContext.SaveChangesAsync(cancellationToken);
            return Unauthorized("Mã xác thực 2FA không chính xác.");
        }
        if (!user.TryConsumeTwoFactorStep(step))
            return Unauthorized(CodeAlreadyUsed);

        user.EnableTwoFactor();
        // Cấp bộ mã khôi phục ngay khi bật: mất điện thoại vẫn đăng nhập được. Mã thô chỉ trả lần này.
        var recoveryCodes = SecondFactor.IssueRecoveryCodes(user);
        _dbContext.AuditLogs.Add(SecurityAudit.Event(
            SecurityAudit.TwoFactorEnabled, user, "Bật bảo mật 2 lớp.", command.IpAddress, command.UserAgent));
        await _dbContext.SaveChangesAsync(cancellationToken);

        return Result<AuthResponse>.Success(AuthResponseFactory.WithoutToken(
            user, "Bảo mật 2FA đã được kích hoạt thành công cho tài khoản của bạn.") with
        {
            RecoveryCodes = recoveryCodes
        });
    }

    private async Task<Result<AuthResponse>> CompleteLoginChallengeAsync(
        VerifyTwoFactorCommand command, CancellationToken cancellationToken)
    {
        // Email lấy từ thử thách do server cấp ở bước mật khẩu; email trong body (nếu có) phải trùng.
        var email = AuthSecrets.NormalizeEmail(command.ChallengeEmail!);
        if (!string.IsNullOrWhiteSpace(command.Email) && AuthSecrets.NormalizeEmail(command.Email) != email)
            return Unauthorized("Thông tin tài khoản hoặc cấu hình 2FA không hợp lệ.");

        var user = await _dbContext.Users.FirstOrDefaultAsync(u => u.Email == email, cancellationToken);

        if (user is null || !user.IsActive || !user.TwoFactorEnabled || string.IsNullOrEmpty(user.TwoFactorSecret))
            return Unauthorized("Thông tin tài khoản hoặc cấu hình 2FA không hợp lệ.");

        if (await SecurityAudit.IsTwoFactorBlockedAsync(_dbContext, user.Id, cancellationToken))
            return Unauthorized("Nhập sai mã xác thực quá nhiều lần. Vui lòng thử lại sau 15 phút.");

        // Mã 6 số từ Authenticator hoặc mã khôi phục (mất điện thoại); cả hai chỉ dùng một lần
        var outcome = SecondFactor.Verify(user, _totpService, command.Code);
        if (outcome == SecondFactor.Outcome.AlreadyUsed)
            return Unauthorized(CodeAlreadyUsed);
        if (outcome == SecondFactor.Outcome.Invalid)
        {
            _dbContext.AuditLogs.Add(SecurityAudit.Event(
                SecurityAudit.TwoFactorFailed, user, "Đăng nhập thất bại: sai mã xác thực 2 lớp.", command.IpAddress, command.UserAgent,
                LoginMethod.TwoFactor, LoginFailureReason.InvalidTwoFactorCode));
            await _dbContext.SaveChangesAsync(cancellationToken);
            return Unauthorized("Mã xác thực 2FA hoặc mã khôi phục không chính xác.");
        }

        string? rememberToken = null;
        if (command.RememberDevice)
        {
            rememberToken = AuthSecrets.NewRememberDeviceToken();
            _dbContext.UserRememberedDevices.Add(UserRememberedDevice.Create(
                userId: user.Id,
                tokenHash: AuthSecrets.HashToken(rememberToken),
                expiresAt: DateTime.UtcNow.Add(AuthSecrets.RememberDeviceLifetime),
                deviceName: command.DeviceName));
        }
        // Lưu bước TOTP đã dùng (và thiết bị ghi nhớ nếu có) trước khi phát phiên
        await _dbContext.SaveChangesAsync(cancellationToken);

        var message = outcome == SecondFactor.Outcome.RecoveryCode
            ? $"Đăng nhập bằng mã khôi phục. Còn {user.TwoFactorRecoveryCodesLeft} mã; hãy tạo bộ mã mới hoặc thiết lập lại 2FA nếu đã mất điện thoại."
            : command.RememberDevice
                ? "Xác thực 2FA thành công. Thiết bị này đã được ghi nhớ trong 30 ngày."
                : "Xác thực 2FA và đăng nhập thành công.";

        return Result<AuthResponse>.Success(
            await AuthResponseFactory.SignedInAsync(_dbContext, cancellationToken, user, _jwtTokenGenerator, message, rememberToken,
                deviceName: DeviceDetector.DetectDevice(command.UserAgent), ipAddress: command.IpAddress, userAgent: command.UserAgent,
                method: outcome == SecondFactor.Outcome.RecoveryCode ? LoginMethod.RecoveryCode : LoginMethod.TwoFactor));
    }

    private const string CodeAlreadyUsed =
        "Mã xác thực 2FA này đã được dùng. Vui lòng chờ mã mới trong ứng dụng Authenticator.";

    private static Result<AuthResponse> Unauthorized(string message)
        => Result<AuthResponse>.Failure(message, ResultErrorCodes.Unauthorized);
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Auth.Models;
using PanelForge.Application.Features.Auth.Common;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Common.Interfaces.Persistence;

namespace PanelForge.Application.Features.Auth.Commands.VerifyEmail;

/// <summary>POST /api/auth/verify-email — xác thực email bằng OTP, thành công thì đăng nhập luôn.</summary>
public sealed record VerifyEmailCommand(string Email, string Token, string? IpAddress = null, string? UserAgent = null)
    : IRequest<Result<AuthResponse>>;

public sealed class VerifyEmailCommandHandler : IRequestHandler<VerifyEmailCommand, Result<AuthResponse>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IJwtTokenGenerator _jwtTokenGenerator;

    public VerifyEmailCommandHandler(IPanelForgeDbContext dbContext, IJwtTokenGenerator jwtTokenGenerator)
    {
        _dbContext = dbContext;
        _jwtTokenGenerator = jwtTokenGenerator;
    }

    public async Task<Result<AuthResponse>> Handle(VerifyEmailCommand command, CancellationToken cancellationToken)
    {
        const string invalidOtpMessage = "Email hoặc mã xác thực không hợp lệ.";
        var email = AuthSecrets.NormalizeEmail(command.Email);
        var user = await _dbContext.Users.FirstOrDefaultAsync(u => u.Email == email, cancellationToken);
        if (user is null || !user.IsActive || user.IsEmailConfirmed)
            return Result<AuthResponse>.Failure(invalidOtpMessage);

        if (!AuthSecrets.OtpMatches(user.EmailVerificationToken, command.Token))
        {
            user.RegisterFailedOtp();
            await _dbContext.SaveChangesAsync(cancellationToken);
            return Result<AuthResponse>.Failure(invalidOtpMessage);
        }

        if (AuthSecrets.IsExpired(user.EmailVerificationTokenExpiresAt))
            return Result<AuthResponse>.Failure(invalidOtpMessage);

        user.ConfirmEmail();
        await _dbContext.SaveChangesAsync(cancellationToken);

        return Result<AuthResponse>.Success(await AuthResponseFactory.SignedInAsync(_dbContext, cancellationToken, 
            user, _jwtTokenGenerator, "Xác thực tài khoản thành công!",
            deviceName: DeviceDetector.DetectDevice(command.UserAgent), ipAddress: command.IpAddress, userAgent: command.UserAgent,
            method: LoginMethod.EmailVerification));
    }
}

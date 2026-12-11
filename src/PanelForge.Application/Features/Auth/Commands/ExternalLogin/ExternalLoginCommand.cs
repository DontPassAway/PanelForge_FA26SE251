using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Auth.Models;
using PanelForge.Application.Features.Auth.Common;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Identity;

namespace PanelForge.Application.Features.Auth.Commands.ExternalLogin;

/// <summary>
/// POST /api/auth/external-login — đăng nhập bằng ID token của nhà cung cấp ngoài (Firebase).
/// Khớp theo Firebase uid; chưa có thì cần email đã xác thực để tạo mới hoặc liên kết tài khoản chưa gắn uid.
/// </summary>
public sealed record ExternalLoginCommand(string IdToken, string? IpAddress = null, string? UserAgent = null)
    : IRequest<Result<AuthResponse>>;

public sealed class ExternalLoginCommandHandler : IRequestHandler<ExternalLoginCommand, Result<AuthResponse>>
{
    private readonly IPanelForgeDbContext _dbContext;
    private readonly IExternalIdentityVerifier _identityVerifier;
    private readonly IJwtTokenGenerator _jwtTokenGenerator;

    public ExternalLoginCommandHandler(
        IPanelForgeDbContext dbContext,
        IExternalIdentityVerifier identityVerifier,
        IJwtTokenGenerator jwtTokenGenerator)
    {
        _dbContext = dbContext;
        _identityVerifier = identityVerifier;
        _jwtTokenGenerator = jwtTokenGenerator;
    }

    public async Task<Result<AuthResponse>> Handle(ExternalLoginCommand command, CancellationToken cancellationToken)
    {
        var identity = await _identityVerifier.VerifyAsync(command.IdToken, cancellationToken);
        switch (identity.Status)
        {
            case ExternalIdentityStatus.NotConfigured:
                return Result<AuthResponse>.Failure(identity.ErrorMessage!);
            case ExternalIdentityStatus.InvalidToken:
                return Result<AuthResponse>.Failure(identity.ErrorMessage!, ResultErrorCodes.Unauthorized);
        }

        if (string.IsNullOrWhiteSpace(identity.Email))
            return Result<AuthResponse>.Failure("Firebase Token không chứa thông tin email hợp lệ.");

        var uid = identity.Uid!;
        var email = AuthSecrets.NormalizeEmail(identity.Email);

        // Web gọi external-login hai lần gần như cùng lúc (sau signInWithPopup và trong onAuthStateChanged).
        // Với tài khoản mới, cả hai request đều không thấy user và cùng insert; request thua đụng
        // ix_users_email / ix_users_firebase_uid. Bỏ bản insert đó rồi đọc lại: lúc này tài khoản đã có.
        for (var attempt = 1; ; attempt++)
        {
            var (result, created) = await ResolveUserAsync(identity, uid, email, cancellationToken);
            if (!result.IsSuccess)
                return Result<AuthResponse>.Failure(result.ErrorMessage!, result.ErrorCode);

            try
            {
                await _dbContext.SaveChangesAsync(cancellationToken);
                return await SignInAsync(result.Value!, command, cancellationToken);
            }
            catch (DbUpdateException ex) when (created && IsDuplicateUser(ex))
            {
                _dbContext.Users.Remove(result.Value!);
                if (attempt >= MaxAttempts)
                    return Result<AuthResponse>.Failure(
                        "Tài khoản đang được tạo bởi một lượt đăng nhập khác. Vui lòng thử lại.", ResultErrorCodes.Conflict);
            }
        }
    }

    private const int MaxAttempts = 2;

    private static bool IsDuplicateUser(DbUpdateException ex)
        => DbErrors.IsUniqueViolation(ex, "ix_users_email") || DbErrors.IsUniqueViolation(ex, "ix_users_firebase_uid");

    private async Task<(Result<User> Result, bool Created)> ResolveUserAsync(
        ExternalIdentityResult identity, string uid, string email, CancellationToken cancellationToken)
    {
        var user = await _dbContext.Users.FirstOrDefaultAsync(u => u.FirebaseUid == uid, cancellationToken);

        // Ghép theo email chỉ khi Firebase đã xác thực email đó, và chỉ vào tài khoản chưa gắn Firebase uid nào:
        // nếu không, ai tạo được tài khoản Firebase mang email nạn nhân sẽ nhận phiên của nạn nhân.
        if (user is null)
        {
            if (!identity.EmailVerified)
                return (Result<User>.Failure(
                    "Email của tài khoản này chưa được nhà cung cấp xác thực.", ResultErrorCodes.Unauthorized), false);

            user = await _dbContext.Users.FirstOrDefaultAsync(u => u.Email == email, cancellationToken);
            if (user is not null && !string.IsNullOrEmpty(user.FirebaseUid))
                return (Result<User>.Failure(
                    "Email này đã liên kết với một tài khoản đăng nhập khác.", ResultErrorCodes.Unauthorized), false);
        }

        if (user is null)
        {
            user = User.Create(
                email: email,
                fullName: !string.IsNullOrWhiteSpace(identity.Name) ? identity.Name : email.Split('@')[0],
                passwordHash: null,
                firebaseUid: uid,
                avatarUrl: identity.PictureUrl);
            user.ConfirmEmail();
            _dbContext.Users.Add(user);
            return (Result<User>.Success(user), true);
        }

        if (!user.IsActive)
            return (Result<User>.Failure("Tài khoản này đã bị vô hiệu hóa.", ResultErrorCodes.Unauthorized), false);

        if (string.IsNullOrEmpty(user.FirebaseUid))
            user.LinkFirebase(uid);

        if (!user.IsEmailConfirmed && identity.EmailVerified)
            user.ConfirmEmail();

        return (Result<User>.Success(user), false);
    }

    private async Task<Result<AuthResponse>> SignInAsync(User user, ExternalLoginCommand command, CancellationToken cancellationToken)
    {
        if (user.TwoFactorEnabled)
            return Result<AuthResponse>.Success(AuthResponseFactory.TwoFactorChallenge(user));

        return Result<AuthResponse>.Success(await AuthResponseFactory.SignedInAsync(_dbContext, cancellationToken, 
            user, _jwtTokenGenerator, "Đăng nhập mạng xã hội thành công.",
            deviceName: DeviceDetector.DetectDevice(command.UserAgent), ipAddress: command.IpAddress, userAgent: command.UserAgent,
            method: LoginMethod.ExternalProvider));
    }
}

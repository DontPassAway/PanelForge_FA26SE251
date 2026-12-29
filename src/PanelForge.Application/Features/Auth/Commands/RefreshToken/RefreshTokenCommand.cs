using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Auth.Common;
using PanelForge.Application.Features.Auth.Models;
using PanelForge.Domain.Entities.Identity;

namespace PanelForge.Application.Features.Auth.Commands.RefreshToken;

/// <summary>
/// POST /api/auth/refresh — đổi refresh token lấy access JWT mới. Xoay vòng: token cũ bị thu hồi, phát token mới.
/// Token ĐÃ ĐƯỢC THAY bằng token mới mà bị dùng lại (nghi bị đánh cắp) → thu hồi toàn bộ phiên của user.
/// Trừ vài giây ngay sau khi thay: tab khác của cùng trình duyệt có thể đã gửi token cũ trước khi nhận cookie mới.
/// Token cuối cùng của một phiên bị đăng xuất thì chỉ bị từ chối: thiết bị vừa bị đăng xuất từ xa luôn thử làm mới một lần.
/// </summary>
public sealed record RefreshTokenCommand(
    string RefreshToken,
    string? IpAddress = null,
    string? UserAgent = null) : IRequest<Result<AuthResponse>>, ITransactionalCommand;

public sealed class RefreshTokenCommandHandler : IRequestHandler<RefreshTokenCommand, Result<AuthResponse>>
{
    private const string Invalid = "Phiên đăng nhập không hợp lệ hoặc đã hết hạn. Vui lòng đăng nhập lại.";

    private static readonly TimeSpan RotationGrace = TimeSpan.FromSeconds(10);

    private readonly IPanelForgeDbContext _dbContext;
    private readonly IJwtTokenGenerator _jwtTokenGenerator;

    public RefreshTokenCommandHandler(IPanelForgeDbContext dbContext, IJwtTokenGenerator jwtTokenGenerator)
    {
        _dbContext = dbContext;
        _jwtTokenGenerator = jwtTokenGenerator;
    }

    public async Task<Result<AuthResponse>> Handle(RefreshTokenCommand command, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.RefreshToken))
            return Unauthorized();

        var hash = AuthSecrets.HashToken(command.RefreshToken.Trim());
        var presented = await _dbContext.RefreshTokens.AsNoTracking()
            .Where(t => t.TokenHash == hash)
            .Select(t => new { t.UserId, t.SessionId, t.CreatedAt, t.RevokedAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (presented is null)
            return Unauthorized();

        // Vừa bị thay thì đi tiếp như hai request song song: bên dưới vẫn đòi phiên còn token hiệu lực.
        if (presented.RevokedAt is { } revokedAt && DateTime.UtcNow - revokedAt > RotationGrace)
        {
            var wasRotated = await _dbContext.RefreshTokens.AnyAsync(
                t => t.SessionId == presented.SessionId && t.CreatedAt > presented.CreatedAt, cancellationToken);
            if (wasRotated)
            {
                await RefreshTokenRevocation.RevokeAllAsync(_dbContext, presented.UserId, cancellationToken, reason: "phát hiện refresh token bị dùng lại");
                await _dbContext.SaveChangesAsync(cancellationToken);
            }
            return Unauthorized();
        }

        // Từ đây việc thu hồi phiên phải chờ, và ngược lại. Đọc lại từ DB sau khi có khoá: token còn hiệu lực, hoặc vừa được
        // một request song song (hai tab) xoay vòng trong cùng phiên; phiên đã bị thu hồi thì không phát token mới.
        await _dbContext.LockUserAsync(presented.UserId, cancellationToken);
        var isCurrent = await _dbContext.RefreshTokens.AnyAsync(t => t.TokenHash == hash && t.RevokedAt == null, cancellationToken);
        if (!isCurrent && !await _dbContext.RefreshTokens.AnyAsync(
                t => t.SessionId == presented.SessionId && t.RevokedAt == null, cancellationToken))
            return Unauthorized();

        var stored = await _dbContext.RefreshTokens
            .Include(t => t.User)
            .FirstAsync(t => t.TokenHash == hash, cancellationToken);

        if (stored.IsExpired || !stored.User.IsActive)
            return Unauthorized();

        // V1.2: session policy theo Workspace. Chỉ từ chối, không thu hồi: token bị từ chối mà bị dùng lại sẽ không bị
        // coi là "token đã thu hồi bị lộ" và kéo theo thu hồi các phiên khác của user.
        var now = DateTime.UtcNow;
        var policy = await SessionPolicy.ForUserAsync(_dbContext, stored.UserId, cancellationToken);
        if (policy.IsSessionExpired(stored.SessionStartedAt, now) || policy.IsIdle(stored.LastActiveAt, now))
            return Unauthorized();

        if (isCurrent) stored.Revoke();
        var newToken = AuthSecrets.NewRefreshToken();
        var ip = command.IpAddress ?? stored.IpAddress;
        var ua = command.UserAgent ?? stored.UserAgent;
        var deviceName = stored.DeviceName ?? DeviceDetector.DetectDevice(ua);

        _dbContext.RefreshTokens.Add(Domain.Entities.Identity.RefreshToken.Create(
            stored.UserId,
            AuthSecrets.HashToken(newToken),
            policy.ExpiryFor(stored.SessionStartedAt, now),
            stored.SessionId,
            stored.SessionStartedAt,
            deviceName,
            ip,
            ua,
            now));
        await _dbContext.SaveChangesAsync(cancellationToken);

        return Result<AuthResponse>.Success(AuthResponseFactory.Build(
            stored.User, _jwtTokenGenerator, "Làm mới phiên đăng nhập thành công.", null, newToken, stored.SessionId));
    }

    private static Result<AuthResponse> Unauthorized() => Result<AuthResponse>.Failure(Invalid, ResultErrorCodes.Unauthorized);
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Auth.Common;
using PanelForge.Domain.Entities.Audit;

namespace PanelForge.Application.Features.Auth.Commands.Logout;

/// <summary>
/// POST /api/auth/logout — thu hồi phiên hiện tại: theo refresh token nếu client gửi, không thì theo claim session_id của
/// access token (client Bearer/mobile thường không gửi refresh token khi đăng xuất; bỏ qua thì token cũ vẫn dùng được).
/// </summary>
public sealed record LogoutCommand(Guid UserId, string? RefreshToken, Guid? SessionId = null) : IRequest<Result<bool>>;

public sealed class LogoutCommandHandler : IRequestHandler<LogoutCommand, Result<bool>>
{
    private readonly IPanelForgeDbContext _dbContext;

    public LogoutCommandHandler(IPanelForgeDbContext dbContext) => _dbContext = dbContext;

    public async Task<Result<bool>> Handle(LogoutCommand command, CancellationToken cancellationToken)
    {
        PanelForge.Domain.Entities.Identity.RefreshToken? stored = null;
        if (!string.IsNullOrWhiteSpace(command.RefreshToken))
        {
            var hash = AuthSecrets.HashToken(command.RefreshToken.Trim());
            stored = await _dbContext.RefreshTokens
                .FirstOrDefaultAsync(t => t.TokenHash == hash && t.UserId == command.UserId, cancellationToken);
        }
        else if (command.SessionId is { } sessionId)
        {
            // Mọi token còn hiệu lực của phiên: AccessTokenGuard coi phiên còn sống nếu còn bất kỳ token nào chưa thu hồi.
            var active = await _dbContext.RefreshTokens
                .Where(t => t.SessionId == sessionId && t.UserId == command.UserId && t.RevokedAt == null)
                .ToListAsync(cancellationToken);
            foreach (var token in active.Skip(1))
                token.Revoke();
            stored = active.FirstOrDefault();
        }

        if (stored is not null)
        {
            stored.Revoke();
            var email = await _dbContext.Users
                .Where(u => u.Id == command.UserId).Select(u => u.Email).FirstOrDefaultAsync(cancellationToken);
            _dbContext.AuditLogs.Add(AuditLog.Create(
                action: SecurityAudit.Logout, entityName: "Session", entityId: stored.SessionId.ToString(),
                userId: command.UserId, userEmail: email, details: "Đăng xuất."));
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        return Result<bool>.Success(true);
    }
}

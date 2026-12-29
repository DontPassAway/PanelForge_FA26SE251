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
public sealed record LogoutCommand(Guid UserId, string? RefreshToken, Guid? SessionId = null) : IRequest<Result<bool>>, ITransactionalCommand;

public sealed class LogoutCommandHandler : IRequestHandler<LogoutCommand, Result<bool>>
{
    private readonly IPanelForgeDbContext _dbContext;

    public LogoutCommandHandler(IPanelForgeDbContext dbContext) => _dbContext = dbContext;

    public async Task<Result<bool>> Handle(LogoutCommand command, CancellationToken cancellationToken)
    {
        // Khoá user như RevokeSession: lần làm mới token chạy cùng lúc không phát được token mới cho phiên vừa đăng xuất.
        await _dbContext.LockUserAsync(command.UserId, cancellationToken);

        var sessionId = command.SessionId;
        if (!string.IsNullOrWhiteSpace(command.RefreshToken))
        {
            var hash = AuthSecrets.HashToken(command.RefreshToken.Trim());
            sessionId = await _dbContext.RefreshTokens
                .Where(t => t.TokenHash == hash && t.UserId == command.UserId)
                .Select(t => (Guid?)t.SessionId)
                .FirstOrDefaultAsync(cancellationToken) ?? sessionId;
        }

        // Mọi token còn hiệu lực của phiên (hai tab làm mới cùng lúc tạo ra hai token): AccessTokenGuard coi phiên còn sống
        // nếu còn bất kỳ token nào chưa thu hồi.
        var active = await _dbContext.RefreshTokens
            .Where(t => t.SessionId == sessionId && t.UserId == command.UserId && t.RevokedAt == null)
            .ToListAsync(cancellationToken);
        if (active.Count > 0)
        {
            foreach (var token in active)
                token.Revoke();
            var email = await _dbContext.Users
                .Where(u => u.Id == command.UserId).Select(u => u.Email).FirstOrDefaultAsync(cancellationToken);
            _dbContext.AuditLogs.Add(AuditLog.Create(
                action: SecurityAudit.Logout, entityName: "Session", entityId: sessionId.ToString(),
                userId: command.UserId, userEmail: email, details: "Đăng xuất."));
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        return Result<bool>.Success(true);
    }
}

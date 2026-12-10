using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Auth.Common;

namespace PanelForge.Application.Features.Auth.Commands.RevokeSessions;

/// <summary>
/// Đăng xuất từ xa hàng loạt cho chính tài khoản: có <paramref name="KeepSessionId"/> = mọi thiết bị trừ phiên đó,
/// null = mọi thiết bị (kể cả phiên hiện tại) và quên luôn các thiết bị tin cậy được bỏ qua 2FA.
/// </summary>
public sealed record RevokeSessionsCommand(
    Guid UserId, Guid? KeepSessionId, string? IpAddress = null, string? UserAgent = null)
    : IRequest<Result<RevokedSessionsResponse>>, ITransactionalCommand;

/// <param name="RevokedCount">Số phiên chưa hết hạn vừa bị đăng xuất.</param>
/// <param name="CurrentSessionRevoked">True = phiên đang dùng cũng đã kết thúc, client phải đăng nhập lại.</param>
public sealed record RevokedSessionsResponse(int RevokedCount, bool CurrentSessionRevoked);

public sealed class RevokeSessionsCommandHandler(IPanelForgeDbContext db)
    : IRequestHandler<RevokeSessionsCommand, Result<RevokedSessionsResponse>>
{
    public async Task<Result<RevokedSessionsResponse>> Handle(RevokeSessionsCommand command, CancellationToken ct)
    {
        await db.LockUserAsync(command.UserId, ct);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == command.UserId, ct);
        if (user is null)
            return Result<RevokedSessionsResponse>.Failure("Người dùng không tồn tại.", ResultErrorCodes.Unauthorized);

        var tokens = await db.RefreshTokens
            .Where(t => t.UserId == command.UserId && t.RevokedAt == null
                        && (command.KeepSessionId == null || t.SessionId != command.KeepSessionId))
            .ToListAsync(ct);
        var revokedCount = tokens.Where(t => !t.IsExpired).Select(t => t.SessionId).Distinct().Count();
        foreach (var token in tokens)
            token.Revoke();

        var revokeAll = command.KeepSessionId is null;
        if (revokeAll)
        {
            var trustedDevices = await db.UserRememberedDevices.Where(d => d.UserId == command.UserId).ToListAsync(ct);
            foreach (var device in trustedDevices)
                db.UserRememberedDevices.Remove(device);
        }

        // Bấm lại khi không còn thiết bị nào khác thì không có gì để ghi
        if (revokedCount > 0)
            db.AuditLogs.Add(SecurityAudit.Event(
                revokeAll ? SecurityAudit.AllSessionsRevoked : SecurityAudit.OtherSessionsRevoked, user,
                $"Đăng xuất {revokedCount} thiết bị{(revokeAll ? ", gồm cả thiết bị đang dùng" : " khác")}.",
                command.IpAddress, command.UserAgent));

        await db.SaveChangesAsync(ct);
        return Result<RevokedSessionsResponse>.Success(new RevokedSessionsResponse(revokedCount, revokeAll));
    }
}

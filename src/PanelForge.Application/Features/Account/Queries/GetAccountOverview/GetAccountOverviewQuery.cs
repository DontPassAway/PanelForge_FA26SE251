using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Account.Common;
using PanelForge.Application.Features.Auth.Common;
using PanelForge.Application.Features.Auth.Queries.GetActiveSessions;

namespace PanelForge.Application.Features.Account.Queries.GetAccountOverview;

/// <summary>GET /api/account/me — hồ sơ và tổng quan bảo mật của chính tài khoản đang đăng nhập (mọi vai trò).</summary>
public sealed record GetAccountOverviewQuery(Guid UserId, Guid? CurrentSessionId) : IRequest<Result<AccountOverviewDto>>;

/// <param name="SystemRole">User | Admin | Publisher.</param>
/// <param name="CanEditProfile">False với Admin: hồ sơ Admin chỉ đọc.</param>
public sealed record AccountOverviewDto(
    Guid UserId,
    string DisplayName,
    string Email,
    bool IsEmailConfirmed,
    string? PhoneNumber,
    string? AvatarUrl,
    string? ProfileCoverPresetId,
    string? PreferredReadingLanguage,
    string SystemRole,
    bool IsActive,
    bool CanEditProfile,
    DateTime CreatedAt,
    AccountSecurityDto Security);

/// <param name="LastSuccessfulLoginAt">Null = chưa có lần đăng nhập nào được ghi nhận.</param>
/// <param name="HasPassword">False = tài khoản chỉ đăng nhập mạng xã hội, không đổi mật khẩu được.</param>
/// <param name="LastPasswordChangedAt">Null = không có mật khẩu, hoặc đổi trước khi hệ thống bắt đầu ghi nhận.</param>
/// <param name="CurrentSession">Null khi token không mang mã phiên.</param>
public sealed record AccountSecurityDto(
    DateTime? LastSuccessfulLoginAt,
    bool HasPassword,
    DateTime? LastPasswordChangedAt,
    bool TwoFactorEnabled,
    int TwoFactorRecoveryCodesLeft,
    int ActiveSessionCount,
    int MaxConcurrentSessions,
    ActiveSessionDto? CurrentSession,
    DateTime? LastSecurityEventAt);

public sealed class GetAccountOverviewQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetAccountOverviewQuery, Result<AccountOverviewDto>>
{
    public async Task<Result<AccountOverviewDto>> Handle(GetAccountOverviewQuery query, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == query.UserId, ct);
        if (user is null)
            return Result<AccountOverviewDto>.Failure("Người dùng không tồn tại.", ResultErrorCodes.NotFound);

        var sessions = await new GetActiveSessionsQueryHandler(db)
            .Handle(new GetActiveSessionsQuery(user.Id, query.CurrentSessionId), ct);
        var lastLogin = await db.AuditLogs
            .Where(a => a.UserId == user.Id && a.Action == SecurityAudit.Login)
            .MaxAsync(a => (DateTime?)a.TimestampUtc, ct);
        var lastEvent = await db.AuditLogs
            .Where(AccountSecurityEvents.OfAccount(user.Id))
            .MaxAsync(a => (DateTime?)a.TimestampUtc, ct);

        return Result<AccountOverviewDto>.Success(new AccountOverviewDto(
            user.Id,
            user.FullName,
            user.Email,
            user.IsEmailConfirmed,
            user.PhoneNumber,
            user.AvatarUrl,
            user.ProfileCoverPresetId,
            user.PreferredReadingLanguage,
            user.Role.ToString(),
            user.IsActive,
            CanEditProfile: user.Role != Domain.Enums.SystemRole.Admin,
            user.CreatedAt,
            new AccountSecurityDto(
                lastLogin,
                HasPassword: !string.IsNullOrEmpty(user.PasswordHash),
                user.LastPasswordChangedAt,
                user.TwoFactorEnabled,
                user.TwoFactorRecoveryCodesLeft,
                sessions.Sessions.Count,
                sessions.MaxConcurrentSessions,
                sessions.Sessions.FirstOrDefault(s => s.IsCurrent),
                lastEvent)));
    }
}

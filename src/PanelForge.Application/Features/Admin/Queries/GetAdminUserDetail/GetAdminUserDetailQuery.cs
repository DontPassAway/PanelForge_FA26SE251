using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Admin.Models;
using PanelForge.Application.Features.Audit.Common;
using PanelForge.Application.Features.Auth.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Admin.Queries.GetAdminUserDetail;

/// <summary>GET /api/admin/users/{id} — trang chi tiết tài khoản cho Admin (OPS-30, UC-01, BR-18).</summary>
public sealed record GetAdminUserDetailQuery(Guid UserId, int ActivityLimit = 20) : IRequest<Result<AdminUserDetailDto>>;

public sealed class GetAdminUserDetailQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetAdminUserDetailQuery, Result<AdminUserDetailDto>>
{
    public async Task<Result<AdminUserDetailDto>> Handle(GetAdminUserDetailQuery q, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == q.UserId, ct);
        if (user is null)
            return Result<AdminUserDetailDto>.Failure("Không tìm thấy tài khoản.", ResultErrorCodes.NotFound);

        var now = DateTime.UtcNow;
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        // Cùng điều kiện "phiên còn hiệu lực" với màn Thiết bị đăng nhập của chính người dùng (GetActiveSessions).
        var policy = await SessionPolicy.ForUserAsync(db, user.Id, ct);
        var tokens = await db.RefreshTokens.AsNoTracking()
            .Where(t => t.UserId == user.Id && t.RevokedAt == null && t.ExpiresAt > now)
            .ToListAsync(ct);
        var sessions = tokens
            .Where(t => !policy.IsSessionExpired(t.SessionStartedAt, now) && !policy.IsIdle(t.LastActiveAt, now))
            .GroupBy(t => t.SessionId)
            .Select(g =>
            {
                var latest = g.OrderByDescending(t => t.LastActiveAt).First();
                return new AdminUserSessionDto(g.Key, latest.DeviceName, latest.IpAddress, latest.UserAgent,
                    g.Min(t => t.SessionStartedAt), latest.LastActiveAt, g.Max(t => t.ExpiresAt));
            })
            .OrderByDescending(s => s.LastActiveAt)
            .ToList();
        var lastActiveAt = await db.RefreshTokens.AsNoTracking()
            .Where(t => t.UserId == user.Id)
            .MaxAsync(t => (DateTime?)t.LastActiveAt, ct);

        var memberships = await db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.UserId == user.Id)
            .OrderByDescending(m => m.JoinedAt)
            .Select(m => new AdminUserMembershipDto(
                m.WorkspaceId, m.Workspace.Name, m.Role, m.Status, m.Workspace.OwnerId == user.Id, m.JoinedAt))
            .ToListAsync(ct);


        var walletEntity = await db.ReaderWallets.AsNoTracking()
            .FirstOrDefaultAsync(w => w.UserId == user.Id && !w.IsDeleted, ct);
        var topUpTotal = await db.PaymentTransactions.AsNoTracking()
            .Where(t => t.UserId == user.Id && !t.IsDeleted && t.Type == PaymentTransactionType.Topup && t.Status == PaymentTransactionStatus.Approved)
            .SumAsync(t => (decimal?)t.AmountVnd, ct) ?? 0m;
        var pendingTopUps = await db.PaymentTransactions.AsNoTracking()
            .CountAsync(t => t.UserId == user.Id && !t.IsDeleted && t.Type == PaymentTransactionType.Topup && t.Status == PaymentTransactionStatus.Pending, ct);
        var unlockedEditions = await db.ChapterEntitlements.AsNoTracking()
            .CountAsync(e => e.UserId == user.Id && !e.IsDeleted, ct);
        var recentTx = await db.PaymentTransactions.AsNoTracking()
            .Where(t => t.UserId == user.Id && !t.IsDeleted)
            .OrderByDescending(t => t.CreatedAt)
            .Take(10)
            .Select(t => new AdminUserWalletTransactionDto(
                t.Id, t.OrderCode, t.Type.ToString(), t.AmountVnd, t.Status.ToString(), t.CreatedAt, t.ConfirmedAt))
            .ToListAsync(ct);

        var walletDto = new AdminUserWalletDto(
            BalanceVnd: walletEntity?.BalanceVnd ?? 0m,
            TopUpTotalVnd: topUpTotal,
            UnlockedEditions: unlockedEditions,
            PendingTopUps: pendingTopUps,
            RecentTransactions: recentTx);

        AdminUserResourcePoolDto? poolDto = null;
        var pool = await db.StudioResourcePools.AsNoTracking()
            .FirstOrDefaultAsync(p => p.OwnerId == user.Id && !p.IsDeleted, ct);
        if (pool is not null)
        {
            var ownedStudios = await db.StudioWorkspaces.AsNoTracking()
                .Where(w => w.OwnerId == user.Id && !w.IsDeleted)
                .OrderBy(w => w.Name)
                .Select(w => new { w.Id, w.Name, w.StorageQuotaBytes, w.UsedStorageBytes })
                .ToListAsync(ct);
            var ownedIds = ownedStudios.Select(s => s.Id).ToList();
            var aiConfigs = await db.WorkspaceAiConfigs.AsNoTracking()
                .Where(c => ownedIds.Contains(c.WorkspaceId))
                .Select(c => new { c.WorkspaceId, c.MonthlyTokenQuota, c.UsedTokensCurrentMonth, c.MonthlyTranslationCharacterQuota })
                .ToDictionaryAsync(c => c.WorkspaceId, ct);
            var transUsedByWs = await db.TranslationUsageEntries.AsNoTracking()
                .Where(e => ownedIds.Contains(e.WorkspaceId) && e.Meter == QuotaResourceType.TranslationCharacters && e.CompletedAtUtc >= monthStart)
                .GroupBy(e => e.WorkspaceId)
                .Select(g => new { WorkspaceId = g.Key, Units = g.Sum(x => x.ChargedUnits) })
                .ToDictionaryAsync(x => x.WorkspaceId, x => x.Units, ct);

            var studioRows = ownedStudios.Select(s =>
            {
                aiConfigs.TryGetValue(s.Id, out var aiCfg);
                var tUsed = transUsedByWs.GetValueOrDefault(s.Id);
                return new AdminUserStudioPoolRowDto(
                    s.Id,
                    s.Name,
                    s.StorageQuotaBytes,
                    s.UsedStorageBytes,
                    aiCfg?.MonthlyTokenQuota ?? 0,
                    aiCfg?.UsedTokensCurrentMonth ?? 0,
                    aiCfg?.MonthlyTranslationCharacterQuota ?? 0,
                    tUsed);
            }).ToList();

            poolDto = new AdminUserResourcePoolDto(
                TotalStorageBytes: pool.StorageBytes,
                AllocatedStorageBytes: studioRows.Sum(r => r.AllocatedStorageBytes),
                UsedStorageBytes: studioRows.Sum(r => r.UsedStorageBytes),
                TotalTokens: pool.Tokens,
                AllocatedTokens: studioRows.Sum(r => r.AllocatedTokens),
                UsedTokens: pool.UsedTokens,
                TotalTranslationCharacters: 0,
                AllocatedTranslationCharacters: studioRows.Sum(r => r.AllocatedTranslationCharacters),
                UsedTranslationCharacters: studioRows.Sum(r => r.UsedTranslationCharacters),
                Studios: studioRows);
        }

        var usage = db.AiUsageRecords.AsNoTracking().Where(r => r.UserId == user.Id && r.OccurredAtUtc >= monthStart);
        var aiUsage = new AdminUserAiUsageDto(
            Tokens: await usage.SumAsync(r => (long?)r.TotalTokens, ct) ?? 0,
            Calls: await usage.CountAsync(ct),
            FailedCalls: await usage.CountAsync(r => r.Status != AiUsageStatus.Succeeded, ct));

        var activity = await db.AuditLogs.AsNoTracking()
            .Where(a => a.UserId == user.Id)
            .OrderByDescending(a => a.TimestampUtc)
            .Take(Math.Clamp(q.ActivityLimit, 1, 100))
            .Select(AuditLogFiltering.ToAdminDto)
            .ToListAsync(ct);

        return Result<AdminUserDetailDto>.Success(new AdminUserDetailDto(
            user.Id, user.Email, user.FullName, user.PhoneNumber, user.AvatarUrl, user.Role.ToString(),
            user.CanCreateStudio, user.IsActive, user.IsEmailConfirmed, user.IsPendingInvitation, user.TwoFactorEnabled,
            user.CreatedAt, user.UpdatedAt, lastActiveAt,
            sessions, memberships, walletDto,
            aiUsage,
            activity,
            poolDto));
    }
}

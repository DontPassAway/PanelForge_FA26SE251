using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Quotas.Common;
using PanelForge.Application.Features.Quotas.Models;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Workspaces.Queries.GetWorkspaceUsage;

/// <summary>Một thước đo mức dùng so với giới hạn. Quota 0 = không giới hạn (PercentUsed = null).</summary>
public sealed record UsageMeterDto(long Used, long Quota, bool IsUnlimited, double? PercentUsed);

/// <param name="AiTokens">Null nếu Workspace chưa có cấu hình AI (query này không tự tạo cấu hình).</param>
/// <param name="Images">Ảnh sinh ra trong tháng so với quota; null nếu chưa có cấu hình AI. Quota 0 = không giới hạn.</param>
/// <param name="AiRequests">Lượt gọi AI trong tháng so với quota (OPS-24); null nếu chưa có cấu hình AI.</param>
/// <param name="RequestsPerMinuteLimit">Lượt gọi AI tối đa mỗi phút, 0 = không giới hạn.</param>
/// <param name="ActiveSessions">Số lượng thiết bị/phiên đang đăng nhập đồng thời của Studio so với quota.</param>
/// <param name="ActiveMemberCount">Số lượng thành viên đang có ít nhất 1 phiên hoạt động.</param>
/// <param name="MaxConcurrentSessionsPerUser">Chính sách số phiên đồng thời tối đa cho mỗi thành viên.</param>
public sealed record WorkspaceUsageDto(
    Guid WorkspaceId,
    UsageMeterDto Storage,
    UsageMeterDto? AiTokens,
    UsageMeterDto? Images = null,
    UsageMeterDto? ActiveSessions = null,
    int? ActiveMemberCount = null,
    int? MaxConcurrentSessionsPerUser = null,
    UsageMeterDto? AiRequests = null,
    int? RequestsPerMinuteLimit = null,
    TranslationMeterDto? TranslationCharacters = null,
    TranslationMeterDto? TranslationTokens = null,
    DateTime? TranslationNextResetAt = null,
    IReadOnlyList<TranslationProviderUsageDto>? TranslationProviderUsage = null,
    bool SharedTokenPool = false);

public sealed record GetWorkspaceUsageQuery(Guid WorkspaceId) : IRequest<Result<WorkspaceUsageDto>>;

public sealed class GetWorkspaceUsageQueryHandler : IRequestHandler<GetWorkspaceUsageQuery, Result<WorkspaceUsageDto>>
{
    private readonly IPanelForgeDbContext _db;

    public GetWorkspaceUsageQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<WorkspaceUsageDto>> Handle(GetWorkspaceUsageQuery q, CancellationToken ct)
    {
        var workspace = await _db.StudioWorkspaces.AsNoTracking()
            .Where(w => w.Id == q.WorkspaceId)
            .Select(w => new { w.StorageQuotaBytes, w.UsedStorageBytes, w.MaxConcurrentSessions, w.SessionIdleTimeoutMinutes })
            .FirstOrDefaultAsync(ct);
        if (workspace is null)
            return Result<WorkspaceUsageDto>.Failure("Workspace không tồn tại.", ResultErrorCodes.NotFound);

        var ai = await _db.WorkspaceAiConfigs.AsNoTracking()
            .Where(c => c.WorkspaceId == q.WorkspaceId)
            .Select(c => new { c.MonthlyTokenQuota, c.UsedTokensCurrentMonth, c.MonthlyImageQuota, c.UsedImagesCurrentMonth,
                c.MonthlyRequestQuota, c.UsedRequestsCurrentMonth, c.RequestsPerMinuteLimit, c.LastResetAt, c.CreatedAt, c.IsPrepaidTokenBudget,
                c.MonthlyTranslationCharacterQuota, c.MonthlyTranslationTokenQuota })
            .FirstOrDefaultAsync(ct);
        // Kho token chung của chủ Studio (2026-12-09): đồng hồ token là của kho
        var pool = await _db.StudioResourcePools.AsNoTracking()
            .Where(p => !p.IsDeleted && _db.StudioWorkspaces.Any(w => w.Id == q.WorkspaceId && w.OwnerId == p.OwnerId))
            .Select(p => new { p.Tokens, p.UsedTokens })
            .FirstOrDefaultAsync(ct);
        // OPS-22: tháng mới mà chưa gọi AI lần nào thì bộ đếm còn số tháng trước; hiện 0
        var aiCounted = ai is not null && WorkspaceAiConfig.IsCountedThisMonth(ai.LastResetAt, ai.CreatedAt, DateTime.UtcNow);

        var memberUserIds = await _db.WorkspaceMembers.AsNoTracking()
            // Người chỉ mới được mời chưa đồng ý chia sẻ gì với studio: không đếm phiên của họ
            .Where(m => m.WorkspaceId == q.WorkspaceId && m.Status == WorkspaceMemberStatus.Active)
            .Select(m => m.UserId)
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        // shortcut: lọc idle theo policy của Workspace này; user có policy chặt hơn ở Workspace khác có thể bị đếm dư
        // tới khi request kế tiếp của họ bị từ chối. Đổi sang SessionPolicy.ForUserAsync từng user nếu cần chính xác tuyệt đối.
        DateTime? idleCutoff = workspace.SessionIdleTimeoutMinutes is { } idle ? now.AddMinutes(-idle) : null;
        var activeTokens = await _db.RefreshTokens.AsNoTracking()
            .Where(t => memberUserIds.Contains(t.UserId) && t.RevokedAt == null && t.ExpiresAt > now
                        && (idleCutoff == null || t.LastActiveAt > idleCutoff))
            .Select(t => new { t.UserId, t.SessionId })
            .ToListAsync(ct);

        var activeSessionsCount = activeTokens.Select(t => t.SessionId).Distinct().Count();
        var activeMembersCount = activeTokens.Select(t => t.UserId).Distinct().Count();

        long sessionQuota = workspace.MaxConcurrentSessions.HasValue && workspace.MaxConcurrentSessions.Value > 0
            ? workspace.MaxConcurrentSessions.Value * Math.Max(1, memberUserIds.Count)
            : 0;

        var usage = await TranslationUsageLedger.ReadUsageAsync(_db, [q.WorkspaceId], now, ct);
        var providerUsage = usage[q.WorkspaceId].OrderBy(r => r.Provider).ThenBy(r => r.Meter).ToArray();

        return Result<WorkspaceUsageDto>.Success(new WorkspaceUsageDto(
            q.WorkspaceId,
            Meter(workspace.UsedStorageBytes, workspace.StorageQuotaBytes),
            pool is not null ? Meter(pool.UsedTokens, pool.Tokens)
                : ai is null ? null : Meter(aiCounted || ai.IsPrepaidTokenBudget ? ai.UsedTokensCurrentMonth : 0, ai.MonthlyTokenQuota),
            ai is null ? null : Meter(aiCounted ? ai.UsedImagesCurrentMonth : 0, ai.MonthlyImageQuota),
            Meter(activeSessionsCount, sessionQuota),
            activeMembersCount,
            workspace.MaxConcurrentSessions,
            ai is null ? null : Meter(aiCounted ? ai.UsedRequestsCurrentMonth : 0, ai.MonthlyRequestQuota),
            ai?.RequestsPerMinuteLimit,
            TranslationUsageLedger.Meter(ai?.MonthlyTranslationCharacterQuota,
                TranslationUsageLedger.SumMeter(providerUsage, QuotaResourceType.TranslationCharacters)),
            TranslationUsageLedger.Meter(ai?.MonthlyTranslationTokenQuota,
                TranslationUsageLedger.SumMeter(providerUsage, QuotaResourceType.TranslationTokens)),
            TranslationPeriod.Next(now), providerUsage, pool is not null));
    }

    private static UsageMeterDto Meter(long used, long quota) =>
        quota <= 0
            ? new UsageMeterDto(used, 0, true, null)
            : new UsageMeterDto(used, quota, false, Math.Round(used * 100.0 / quota, 1));
}

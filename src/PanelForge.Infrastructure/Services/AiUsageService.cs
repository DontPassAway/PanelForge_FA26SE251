using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.StudioResources.Common;
using PanelForge.Domain.Common;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Services;

public sealed class AiUsageService : IAiUsageService
{
    private const string UnconfiguredProvider = "Unconfigured";
    private readonly IPanelForgeDbContext _dbContext;
    private readonly ICurrentUserService _currentUser;

    public AiUsageService(IPanelForgeDbContext dbContext, ICurrentUserService currentUser)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
    }

    public async Task<AiAvailability> CheckAvailabilityAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var config = await _dbContext.WorkspaceAiConfigs
            .FirstOrDefaultAsync(c => c.WorkspaceId == workspaceId, cancellationToken);

        // API nằm ở tuyến nền tảng (plan 24); ở đây chỉ xét hạn mức. Studio không có công tắc AI riêng (2026-12-09).
        if (config is null)
            return AiAvailability.Blocked(AiUsageStatus.Disabled, NoConfigMessage);

        if (ResetIfNewMonth(config))
            await _dbContext.SaveChangesAsync(cancellationToken);

        if (!config.HasQuotaRemaining())
            return AiAvailability.Blocked(AiUsageStatus.QuotaExceeded,
                "Studio đã hết token AI của tháng này. Producer thêm token để dùng tiếp, hoặc bạn làm thủ công.", outOfTokens: true);

        if (config.IsPrepaidTokenBudget
            && await StudioResourceLedger.PoolOfWorkspaceAsync(_dbContext, workspaceId, cancellationToken) is { } pool
            && !pool.HasTokensFor(0))
            return AiAvailability.Blocked(AiUsageStatus.QuotaExceeded, PoolExhaustedMessage, outOfTokens: true);

        return AiAvailability.Available();
    }

    public async Task<AiAvailability> TryStartRequestAsync(Guid workspaceId, long reserveTokens, CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            var config = await _dbContext.WorkspaceAiConfigs
                .FirstOrDefaultAsync(c => c.WorkspaceId == workspaceId, cancellationToken);
            if (config is null)
                return AiAvailability.Blocked(AiUsageStatus.Disabled, NoConfigMessage);

            ResetIfNewMonth(config);
            // Kho chung của chủ Studio chặn token (2026-12-09); kiểm trước để lượt bị từ chối không ghi gì vào Studio
            var pool = config.IsPrepaidTokenBudget
                ? await StudioResourceLedger.PoolOfWorkspaceAsync(_dbContext, workspaceId, cancellationToken)
                : null;
            if (pool is not null && !pool.HasTokensFor(reserveTokens))
                return AiAvailability.Blocked(AiUsageStatus.QuotaExceeded, PoolExhaustedMessage, outOfTokens: true);
            var now = DateTime.UtcNow;
            var decision = config.TryStartRequest(reserveTokens, now);
            if (decision != AiRequestDecision.Accepted)
                return AiAvailability.Blocked(AiUsageStatus.QuotaExceeded, RefusalMessage(config, decision, now),
                    outOfTokens: decision == AiRequestDecision.TokenQuotaExceeded);
            pool?.TryReserveTokens(reserveTokens);
            try
            {
                await _dbContext.SaveChangesAsync(cancellationToken);
                return AiAvailability.Available();
            }
            catch (DbUpdateConcurrencyException ex) when (attempt < MaxConcurrencyRetries)
            {
                await ReloadAsync(ex, config, pool);
            }
        }
    }

    private const string NoConfigMessage = "Studio chưa có cấu hình AI.";
    private const string PoolExhaustedMessage =
        "Studio đã hết token AI. Producer mua thêm token để dùng tiếp, hoặc bạn làm thủ công.";

    private static string RefusalMessage(WorkspaceAiConfig config, AiRequestDecision decision, DateTime now) => decision switch
    {
        AiRequestDecision.MonthlyRequestQuotaExceeded =>
            $"Studio đã dùng hết {config.MonthlyRequestQuota:N0} lượt gọi AI của tháng này. Chờ sang tháng sau, hoặc bạn làm thủ công.",
        AiRequestDecision.RateLimited =>
            $"Studio đang gọi AI quá nhanh. Thử lại sau {config.SecondsUntilRateWindowResets(now)} giây.",
        _ => "Studio không còn đủ token AI cho lượt này. Producer thêm token để dùng tiếp, hoặc bạn làm thủ công."
    };

    public async Task ReleaseReservedTokensAsync(Guid workspaceId, long tokens, CancellationToken cancellationToken = default, DateTime? reservedAtUtc = null)
    {
        if (tokens <= 0) return;
        var reset = false;
        for (var attempt = 0; ; attempt++)
        {
            var config = await _dbContext.WorkspaceAiConfigs
                .FirstOrDefaultAsync(c => c.WorkspaceId == workspaceId, cancellationToken);
            if (config is null) return;

            var now = DateTime.UtcNow;
            reset |= ResetIfNewMonth(config, now);
            // Sang tháng mới thì bộ đếm theo tháng đã về 0, phần giữ chỗ của tháng trước không còn để trả
            // (kể cả khi request khác đã reset tháng trước đó).
            // Token dùng kho chung không reset theo tháng nên luôn trả, cả ở Studio lẫn ở kho.
            var currentMonth = reservedAtUtc is { } reservedAt ? AiMonth.IsSameMonth(reservedAt, now) : !reset;
            if (config.IsPrepaidTokenBudget || currentMonth) config.SettleReservedTokens(tokens, 0);
            var pool = config.IsPrepaidTokenBudget
                ? await StudioResourceLedger.PoolOfWorkspaceAsync(_dbContext, workspaceId, cancellationToken)
                : null;
            pool?.SettleTokens(tokens, 0);
            try
            {
                await _dbContext.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateConcurrencyException ex) when (attempt < MaxConcurrencyRetries)
            {
                await ReloadAsync(ex, config, pool);
            }
        }
    }

    public async Task<AiUsageRecord> RecordAsync(AiUsageEntry entry, CancellationToken cancellationToken = default)
    {
        var config = await _dbContext.WorkspaceAiConfigs
            .FirstOrDefaultAsync(c => c.WorkspaceId == entry.WorkspaceId, cancellationToken);

        var record = AiUsageRecord.Create(
            workspaceId: entry.WorkspaceId,
            feature: entry.Feature,
            provider: !string.IsNullOrWhiteSpace(entry.Provider) ? entry.Provider.Trim() : UnconfiguredProvider,
            status: entry.Status,
            userId: entry.UserId ?? _currentUser.UserId,
            model: entry.Model,
            promptTokens: entry.PromptTokens,
            completionTokens: entry.CompletionTokens,
            costUsd: entry.CostUsd,
            errorMessage: entry.ErrorMessage,
            durationMs: entry.DurationMs,
            credentialId: entry.CredentialId,
            capability: entry.Capability,
            isFallback: entry.IsFallback,
            id: entry.RecordId);

        _dbContext.AiUsageRecords.Add(record);

        // OPS-03: hai lượt AI xong cùng lúc không làm mất token của nhau (xmin): đụng nhau thì đọc lại rồi cộng lại
        StudioResourcePool? pool = null;
        var reset = false;
        for (var attempt = 0; ; attempt++)
        {
            if (config is not null)
            {
                pool ??= config.IsPrepaidTokenBudget
                    ? await StudioResourceLedger.PoolOfWorkspaceAsync(_dbContext, entry.WorkspaceId, cancellationToken)
                    : null;
                var now = DateTime.UtcNow;
                reset |= ResetIfNewMonth(config, now);
                var used = entry.Status == AiUsageStatus.Succeeded || entry.ChargeActualTokens ? record.TotalTokens : 0;
                // Bước dự phòng hoặc request khác có thể đã reset tháng trước khi quyết toán.
                var currentMonth = entry.ReservedAtUtc is { } reservedAt ? AiMonth.IsSameMonth(reservedAt, now) : !reset;
                if (entry.ReservedTokens > 0 && (config.IsPrepaidTokenBudget || currentMonth))
                    config.SettleReservedTokens(entry.ReservedTokens, used);
                else
                    config.RecordUsage(used);
                pool?.SettleTokens(entry.ReservedTokens, used);
            }

            try
            {
                await _dbContext.SaveChangesAsync(cancellationToken);
                return record;
            }
            catch (DbUpdateConcurrencyException ex) when (attempt < MaxConcurrencyRetries)
            {
                await ReloadAsync(ex, config, pool);
            }
        }
    }

    private const int MaxConcurrencyRetries = 3;

    /// <summary>
    /// Đọc lại bản ghi bị xung đột và cả cấu hình Studio lẫn kho đang sửa: lần lưu hỏng không ghi gì, nên phải bỏ phần
    /// vừa cộng ở bộ nhớ trước khi cộng lại (đọc lại bằng truy vấn không làm mới entity đang được theo dõi).
    /// </summary>
    private async Task ReloadAsync(DbUpdateConcurrencyException ex, params object?[] tracked)
    {
        foreach (var entry in ex.Entries)
            await entry.ReloadAsync();
        var db = (DbContext)_dbContext;
        foreach (var entity in tracked)
            if (entity is not null && db.Entry(entity).State == EntityState.Modified)
                await db.Entry(entity).ReloadAsync();
    }

    /// <summary>Hạn mức là theo tháng (UC-02): sang tháng mới (giờ VN, AiMonth) thì đưa UsedTokensCurrentMonth về 0.</summary>
    private static bool ResetIfNewMonth(WorkspaceAiConfig config, DateTime? now = null)
    {
        if (WorkspaceAiConfig.IsCountedThisMonth(config.LastResetAt, config.CreatedAt, now ?? DateTime.UtcNow)) return false;

        config.ResetMonthlyUsage();
        return true;
    }
}

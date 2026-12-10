using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Admin.Models;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Entities.Workspaces;

namespace PanelForge.Application.Features.Admin.Queries.GetSystemStats;

/// <summary>GET /api/admin/system-stats — số liệu tổng quan cho Admin dashboard.</summary>
public sealed record GetSystemStatsQuery(DateOnly? Start = null, DateOnly? End = null) : IRequest<Result<SystemStatsDto>>;

public sealed class GetSystemStatsQueryHandler : IRequestHandler<GetSystemStatsQuery, Result<SystemStatsDto>>
{
    private readonly IPanelForgeDbContext _dbContext;

    public GetSystemStatsQueryHandler(IPanelForgeDbContext dbContext) => _dbContext = dbContext;

    public async Task<Result<SystemStatsDto>> Handle(GetSystemStatsQuery query, CancellationToken cancellationToken)
    {
        var totalUsers     = await _dbContext.Users.CountAsync(cancellationToken);
        var adminCount     = await _dbContext.Users.CountAsync(u => u.Role == SystemRole.Admin, cancellationToken);
        var userCount      = await _dbContext.Users.CountAsync(u => u.Role == SystemRole.User, cancellationToken);
        var workspaceCount = await _dbContext.StudioWorkspaces.CountAsync(cancellationToken);
        var memberCount    = await _dbContext.WorkspaceMembers.CountAsync(cancellationToken);

        var now = DateTime.UtcNow;
        var end = now.Date.AddDays(-((int)now.DayOfWeek + 6) % 7);
        var start = end.AddDays(-56);
        var step = 7;
        if (query.Start != null || query.End != null)
        {
            if (query.Start is not { } first || query.End is not { } last || first > last
                || last.DayNumber - first.DayNumber >= 366 || last == DateOnly.MaxValue)
                return Result<SystemStatsDto>.Failure("Chọn khoảng từ 1 đến 366 ngày.");
            start = first.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            end = last.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            step = (int)Math.Ceiling((end - start).TotalDays / 12);
        }
        var since = now.Date.AddDays(-28);
        var assetStart = start < since ? start : since;
        var users = await _dbContext.Users.AsNoTracking().Where(x => x.CreatedAt >= start && x.CreatedAt < end)
            .GroupBy(x => x.CreatedAt.Date).Select(g => new { Day = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        var studios = await _dbContext.StudioWorkspaces.AsNoTracking()
            .Select(x => new { x.Id, x.Name, x.CreatedAt, x.UsedStorageBytes, x.StorageQuotaBytes })
            .ToListAsync(cancellationToken);
        var assets = await _dbContext.Assets.AsNoTracking().Where(x => x.CreatedAt >= assetStart && x.CreatedAt < now)
            .GroupBy(x => new { x.WorkspaceId, Day = x.CreatedAt.Date })
            .Select(g => new { g.Key.WorkspaceId, g.Key.Day, Bytes = g.Sum(x => x.SizeBytes) })
            .ToListAsync(cancellationToken);
        var ai = await _dbContext.AiUsageRecords.AsNoTracking()
            .Where(x => x.OccurredAtUtc >= start && x.OccurredAtUtc < end)
            .GroupBy(x => x.OccurredAtUtc.Date)
            .Select(g => new { Day = g.Key, Calls = g.Count(), Unsuccessful = g.Count(x => x.Status != AiUsageStatus.Succeeded) })
            .ToListAsync(cancellationToken);
        var translations = await _dbContext.TranslationUsageEntries.AsNoTracking()
            .Where(x => x.CompletedAtUtc >= start && x.CompletedAtUtc < end)
            .GroupBy(x => x.CompletedAtUtc!.Value.Date)
            .Select(g => new { Day = g.Key, Failed = g.Count(x => x.Status == TranslationUsageStatus.Failed),
                Characters = g.Sum(x => x.Meter == QuotaResourceType.TranslationCharacters ? x.ChargedUnits : 0L),
                Tokens = g.Sum(x => x.Meter == QuotaResourceType.TranslationTokens ? x.ChargedUnits : 0L) })
            .ToListAsync(cancellationToken);
        var mail = await _dbContext.EmailDeliveryLogs.AsNoTracking()
            .Where(x => x.CreatedAt >= start && x.CreatedAt < end)
            .GroupBy(x => x.CreatedAt.Date)
            .Select(g => new { Day = g.Key, Sent = g.Count(x => x.Succeeded), Failed = g.Count(x => !x.Succeeded) })
            .ToListAsync(cancellationToken);
        var plans = await (from tx in _dbContext.PaymentTransactions.AsNoTracking()
                           join plan in _dbContext.StudioPlans on tx.StudioPlanId equals (Guid?)plan.Id
                           where !tx.IsDeleted && (tx.Type == PaymentTransactionType.StudioPackage || tx.Type == PaymentTransactionType.StudioResources) && tx.Status == PaymentTransactionStatus.Approved
                                 && (tx.ConfirmedAt ?? tx.CreatedAt) >= start && (tx.ConfirmedAt ?? tx.CreatedAt) < end
                           group tx by new { plan.Id, plan.Name } into g
                           orderby g.Count() descending
                           select new PlanSalesDto(g.Key.Name, g.Count())).ToListAsync(cancellationToken);
        var weeks = Enumerable.Range(0, (int)Math.Ceiling((end - start).TotalDays / step)).Select(index =>
        {
            var monday = start.AddDays(index * step);
            var next = monday.AddDays(step) < end ? monday.AddDays(step) : end;
            bool InWeek(DateTime date) => date >= monday && date < next;
            var calls = ai.Where(x => InWeek(x.Day)).ToList();
            var usage = translations.Where(x => InWeek(x.Day)).ToList();
            var email = mail.Where(x => InWeek(x.Day)).ToList();
            return new OperationsWeekDto(DateOnly.FromDateTime(monday),
                users.Where(x => InWeek(x.Day)).Sum(x => x.Count), studios.Count(x => InWeek(x.CreatedAt)),
                assets.Where(x => InWeek(x.Day)).Sum(x => x.Bytes),
                calls.Sum(x => x.Calls), calls.Sum(x => x.Unsuccessful), usage.Sum(x => x.Failed),
                usage.Sum(x => x.Characters), usage.Sum(x => x.Tokens), email.Sum(x => x.Sent), email.Sum(x => x.Failed));
        }).ToList();

        // Retained uploads are a proxy for growth. Require two distinct upload days and a full observation window.
        var history = assets.Where(x => x.Day >= since && x.Day < now.Date)
            .GroupBy(x => x.WorkspaceId).Where(g => g.Count() >= 2)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Bytes));
        var forecasts = studios.Where(s => s.CreatedAt <= since && s.StorageQuotaBytes > s.UsedStorageBytes
                && s.StorageQuotaBytes > 0 && history.GetValueOrDefault(s.Id) > 0)
            .Select(s => new { s.Id, s.Name, Days = Math.Ceiling((s.StorageQuotaBytes - s.UsedStorageBytes) * 28d / history[s.Id]) })
            .Where(s => s.Days <= 365).OrderBy(s => s.Days).ThenBy(s => s.Name).Take(5)
            .Select(s => new StudioForecastDto(s.Id, s.Name, (int)s.Days)).ToList();

        return Result<SystemStatsDto>.Success(new SystemStatsDto(
            totalUsers, adminCount, userCount, workspaceCount, memberCount, now, weeks, forecasts, plans));
    }
}

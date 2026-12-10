using System.Diagnostics;
using System.Reflection;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Admin.Models;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Admin.Queries.GetSystemHealth;

/// <summary>
/// GET /api/admin/system-health (OPS-32): gọi thử DB, kho file, service AI và đếm việc nền bị kẹt hoặc lỗi từ DB.
/// Ngưỡng "kẹt" bám theo thời gian một việc bình thường cần: run AI im lặng 15 phút, export chờ 30 phút.
/// </summary>
public sealed record GetSystemHealthQuery : IRequest<Result<SystemHealthDto>>;

public sealed class GetSystemHealthQueryHandler(IPanelForgeDbContext db, ISystemHealthProbe probe)
    : IRequestHandler<GetSystemHealthQuery, Result<SystemHealthDto>>
{
    internal static readonly TimeSpan AiRunStuckAfter = TimeSpan.FromMinutes(15);
    internal static readonly TimeSpan ExportStuckAfter = TimeSpan.FromMinutes(30);

    private static readonly DateTime ServerStartedAt = Process.GetCurrentProcess().StartTime.ToUniversalTime();
    private static readonly string? Version = Assembly.GetEntryAssembly()
        ?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

    public async Task<Result<SystemHealthDto>> Handle(GetSystemHealthQuery q, CancellationToken ct)
    {
        var dependencies = await probe.CheckDependenciesAsync(ct);
        var now = DateTime.UtcNow;
        var dayAgo = now.AddDays(-1);

        var signals = new List<OperationalSignalDto>();
        // Nếu DB hỏng thì không đếm được gì: chỉ trả kết quả gọi thử.
        if (dependencies.FirstOrDefault(d => d.Key == "database")?.Status != HealthStatus.Down)
        {
            var stuckRunBefore = now - AiRunStuckAfter;
            var stuckRuns = db.AiWorkflowRuns.AsNoTracking()
                .Where(r => (r.Status == AiRunStatus.Queued || r.Status == AiRunStatus.Running) && r.LastActivityAtUtc < stuckRunBefore);
            signals.Add(await CountAsync("aiRunsStuck", stuckRuns.Select(r => r.LastActivityAtUtc), _ => true, ct));

            var failedRuns = db.AiWorkflowRuns.AsNoTracking()
                .Where(r => (r.Status == AiRunStatus.Failed || r.Status == AiRunStatus.Interrupted) && r.LastActivityAtUtc >= dayAgo);
            signals.Add(await CountAsync("aiRunsFailed24h", failedRuns.Select(r => r.LastActivityAtUtc), _ => true, ct));

            // Hết hạn mức / AI bị tắt là chính sách, không phải lỗi hệ thống
            var failedCalls = db.AiUsageRecords.AsNoTracking()
                .Where(r => (r.Status == AiUsageStatus.Failed || r.Status == AiUsageStatus.ProviderUnavailable) && r.OccurredAtUtc >= dayAgo);
            signals.Add(await CountAsync("aiCallsFailed24h", failedCalls.Select(r => r.OccurredAtUtc), _ => true, ct));

            var failedEmails = db.EmailDeliveryLogs.AsNoTracking()
                .Where(l => !l.Succeeded && l.CreatedAt >= dayAgo);
            signals.Add(await CountAsync("emailsFailed24h", failedEmails.Select(l => l.CreatedAt), _ => true, ct));

            var stuckExportBefore = now - ExportStuckAfter;
            var stuckExports = db.ExportJobs.AsNoTracking()
                .Where(j => (j.Status == ExportJobStatus.Queued || j.Status == ExportJobStatus.Processing) && j.CreatedAt < stuckExportBefore);
            signals.Add(await CountAsync("exportsStuck", stuckExports.Select(j => j.CreatedAt), _ => true, ct));

            var failedExports = db.ExportJobs.AsNoTracking()
                .Where(j => j.Status == ExportJobStatus.Failed && (j.CompletedAt ?? j.CreatedAt) >= dayAgo);
            signals.Add(await CountAsync("exportsFailed24h", failedExports.Select(j => j.CreatedAt), _ => true, ct));

            var openExceptions = db.PaymentExceptions.AsNoTracking()
                .Where(e => e.Status == PaymentExceptionStatus.Open && e.Reason != PaymentExceptionReason.ReaderDispute);
            signals.Add(await CountAsync("paymentExceptions", openExceptions.Select(e => e.CreatedAt), _ => true, ct));

            var openDisputes = db.PaymentExceptions.AsNoTracking()
                .Where(e => e.Status == PaymentExceptionStatus.Open && e.Reason == PaymentExceptionReason.ReaderDispute);
            signals.Add(await CountAsync("paymentDisputes", openDisputes.Select(e => e.CreatedAt), _ => true, ct));

            var configuredCapabilities = await db.AiRoutes.AsNoTracking()
                .Where(r => r.IsEnabled)
                .Select(r => r.Capability)
                .Distinct()
                .CountAsync(ct);
            var totalCapabilities = Enum.GetValues<AiCapability>().Length;
            var missingRoutes = Math.Max(0, totalCapabilities - configuredCapabilities);
            signals.Add(new OperationalSignalDto("aiRoutesMissing", missingRoutes, missingRoutes > 0, null));

            var authFailing = db.AiUsageRecords.AsNoTracking()
                .Where(r => r.OccurredAtUtc >= dayAgo
                    && r.Status == AiUsageStatus.ProviderUnavailable
                    && r.ErrorMessage != null
                    && (r.ErrorMessage.Contains("401") || r.ErrorMessage.Contains("403")));
            signals.Add(await CountAsync("aiAuthFailing", authFailing.Select(r => r.OccurredAtUtc), _ => true, ct));

            var fallback24h = db.AiUsageRecords.AsNoTracking()
                .Where(r => r.IsFallback && r.OccurredAtUtc >= dayAgo);
            signals.Add(await CountAsync("aiFallback24h", fallback24h.Select(r => r.OccurredAtUtc), _ => false, ct));

            var reconciliationMismatch = db.SepayReconciliationDays.AsNoTracking()
                .Where(d => d.Status != SepayReconciliationStatus.Matched);
            signals.Add(await CountAsync("sepayReconciliationMismatch", reconciliationMismatch.Select(d => d.CheckedAtUtc), _ => true, ct));
        }

        var status = dependencies.Count == 0 ? HealthStatus.Healthy : dependencies.Max(d => d.Status);
        return Result<SystemHealthDto>.Success(new SystemHealthDto(status, now, ServerStartedAt, Version, dependencies, signals));
    }

    /// <param name="warnWhenOldest">Có ít nhất một việc thì gọi với mốc cũ nhất để quyết định có cảnh báo không.</param>
    private static async Task<OperationalSignalDto> CountAsync(
        string key, IQueryable<DateTime> timestamps, Func<DateTime, bool> warnWhenOldest, CancellationToken ct)
    {
        var count = await timestamps.CountAsync(ct);
        if (count == 0) return new OperationalSignalDto(key, 0, false, null);
        var oldest = await timestamps.MinAsync(ct);
        return new OperationalSignalDto(key, count, warnWhenOldest(oldest), oldest);
    }
}

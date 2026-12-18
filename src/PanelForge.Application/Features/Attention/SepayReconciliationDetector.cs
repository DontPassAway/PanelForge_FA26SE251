using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Payments.Common;
using PanelForge.Application.Features.Payments.Queries.GetSepayReconciliation;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Attention;

public sealed class SepayReconciliationDetector(
    IPanelForgeDbContext db,
    ISepayTransactionsClient sepayClient,
    ILogger<SepayReconciliationDetector> logger) : IAttentionDetector
{
    public const string DailyScanAction = "SEPAY_RECONCILIATION_SCAN";

    public IReadOnlyList<AttentionKind> Kinds => [AttentionKind.PaymentUnmatched];

    public async Task<IReadOnlyList<AttentionCandidate>> DetectAsync(AttentionScanContext ctx, CancellationToken ct)
    {
        if (!ctx.IsPlatformScan) return [];

        var cutoff = ctx.Now.AddHours(-24);
        if (await db.AuditLogs.AsNoTracking().AnyAsync(a => a.Action == DailyScanAction && a.TimestampUtc > cutoff, ct))
        {
            ctx.SkipAutoClose(Kinds);
            return [];
        }

        var today = DateOnly.FromDateTime(ctx.Now);
        var byId = new Dictionary<long, SepayExternalTx>();
        foreach (var day in new[] { today.AddDays(-1), today })
        {
            var res = await sepayClient.FetchIncomingAsync(day, ct);
            if (!res.IsSuccess)
            {
                if (IsUnconfigured(res.ErrorMessage))
                {
                    logger.LogInformation("SePay API is not configured; skipping daily reconciliation.");
                    db.AuditLogs.Add(AuditLog.Create(DailyScanAction, nameof(SepayReconciliationDay),
                        details: "unconfigured", timestampUtc: ctx.Now));
                    await db.SaveChangesAsync(ct);
                }
                else
                {
                    logger.LogWarning("SePay daily reconciliation fetch failed for {Date}: {Error}", day, res.ErrorMessage);
                }
                ctx.SkipAutoClose(Kinds);
                return [];
            }
            foreach (var tx in res.Value!) byId.TryAdd(tx.Id, tx);
        }

        db.AuditLogs.Add(AuditLog.Create(DailyScanAction, nameof(SepayReconciliationDay), timestampUtc: ctx.Now));
        if (byId.Count == 0)
        {
            await db.SaveChangesAsync(ct);
            return [];
        }

        var refs = byId.Keys.Select(SepayReference.FromId).ToArray();
        var recordedRefs = (await db.PaymentTransactions.AsNoTracking()
                .Where(t => !t.IsDeleted && t.Status == PaymentTransactionStatus.Approved
                    && t.ProviderReference != null && refs.Contains(t.ProviderReference))
                .Select(t => t.ProviderReference!)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var missing = byId.Values.Where(s => !recordedRefs.Contains(SepayReference.FromId(s.Id))).ToList();
        if (missing.Count == 0)
        {
            await db.SaveChangesAsync(ct);
            return [];
        }

        var missingRefs = missing.Select(s => SepayReference.FromId(s.Id)).ToArray();
        var existingExceptionRefs = (await db.PaymentExceptions.AsNoTracking()
                .Where(e => missingRefs.Contains(e.ProviderReference))
                .Select(e => e.ProviderReference)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var admins = await ctx.AdminsAsync(ct);
        var result = new List<AttentionCandidate>(missing.Count);
        foreach (var s in missing)
        {
            var reference = SepayReference.FromId(s.Id);
            if (!existingExceptionRefs.Contains(reference))
            {
                db.PaymentExceptions.Add(PaymentException.Create(
                    orderCode: s.OrderCode,
                    userId: null,
                    amountVnd: s.AmountVnd,
                    reason: PaymentExceptionReason.SePayMissingInSystem,
                    providerReference: reference,
                    bankReferenceCode: s.ReferenceCode,
                    details: $"Giao dịch SePay {reference} ({s.AmountVnd:N0} VNĐ) chưa có trong hệ thống."));
            }

            var notes = admins.Select(id => Notification.Create(
                id,
                NotificationType.PaymentExceptionRecorded,
                "Giao dịch SePay chưa khớp",
                $"Giao dịch SePay {reference} ({s.AmountVnd:N0} VNĐ) chưa có trong hệ thống.")).ToList();

            result.Add(new AttentionCandidate(
                new AttentionKey(AttentionKind.PaymentUnmatched, "SepayTransaction", SepayReference.SubjectGuid(s.Id)),
                Guid.Empty,
                null,
                null,
                AttentionSeverity.Warning,
                notes));
        }

        await db.SaveChangesAsync(ct);
        return result;
    }

    private static bool IsUnconfigured(string? error) =>
        error is not null && error.Contains("Chưa cấu hình", StringComparison.OrdinalIgnoreCase);
}

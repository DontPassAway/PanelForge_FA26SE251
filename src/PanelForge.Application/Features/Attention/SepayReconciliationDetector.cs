using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Payments.Common;
using PanelForge.Application.Features.Payments.Queries.GetSepayReconciliation;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Attention;

/// <summary>
/// Mỗi ngày một lần tải sao kê SePay và ghi ca "thiếu trong hệ thống". Mục cần xử lý bám theo ca còn mở,
/// nên chỉ đóng khi Admin xử lý xong hoặc webhook tới sau, không phụ thuộc lần tải kế tiếp. Không bao giờ chuyển tiền.
/// </summary>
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

        var lastRunAfter = ctx.Now.AddHours(-24);
        if (sepayClient.IsConfigured && !await db.AuditLogs.AnyAsync(
                a => a.Action == DailyScanAction && a.TimestampUtc > lastRunAfter, ct))
            await RecordMissingAsync(ctx.Now, ct);

        var open = await db.PaymentExceptions.AsNoTracking()
            .Where(e => !e.IsDeleted && e.Status == PaymentExceptionStatus.Open
                && e.Reason == PaymentExceptionReason.SePayMissingInSystem
                && !db.PaymentTransactions.Any(t => t.ProviderReference == e.ProviderReference))
            .Select(e => new { e.Id, e.ProviderReference, e.AmountVnd })
            .ToListAsync(ct);
        if (open.Count == 0) return [];

        var admins = await ctx.AdminsAsync(ct);
        return open.Select(e => new AttentionCandidate(
            new AttentionKey(AttentionKind.PaymentUnmatched, nameof(PaymentException), e.Id),
            Guid.Empty, null, null, AttentionSeverity.Critical,
            admins.Select(id => Notification.Create(id, NotificationType.PaymentExceptionRecorded,
                "Giao dịch SePay chưa khớp",
                $"Giao dịch SePay {e.ProviderReference} ({e.AmountVnd:N0} VNĐ) chưa có trong hệ thống.")).ToList())).ToList();
    }

    private async Task RecordMissingAsync(DateTime now, CancellationToken ct)
    {
        // Hai ngày đã trọn: giao dịch hôm nay có thể còn webhook đang trên đường tới.
        var today = DateOnly.FromDateTime(now);
        var byReference = new Dictionary<string, SepayExternalTx>();
        foreach (var day in new[] { today.AddDays(-2), today.AddDays(-1) })
        {
            var statement = await sepayClient.FetchIncomingAsync(day, ct);
            if (!statement.IsSuccess)
            {
                logger.LogWarning("Không tải được sao kê SePay ngày {Date}: {Error}", day, statement.ErrorMessage);
                return;
            }
            foreach (var tx in statement.Value!) byReference.TryAdd(SepayReference.FromId(tx.Id), tx);
        }

        var references = byReference.Keys.ToArray();
        var credited = await db.PaymentTransactions.Where(t => references.Contains(t.ProviderReference!))
            .Select(t => t.ProviderReference!).ToListAsync(ct);
        var recorded = await db.PaymentExceptions.Where(e => references.Contains(e.ProviderReference))
            .Select(e => e.ProviderReference).ToListAsync(ct);
        foreach (var reference in credited.Concat(recorded)) byReference.Remove(reference);

        // Đơn nạp được duyệt tay chưa gắn mã ngân hàng (webhook hỏng): coi lần chuyển đầu đúng số tiền là của đơn đó.
        var orderCodes = byReference.Values.Select(s => s.OrderCode.ToUpperInvariant()).Distinct().ToArray();
        var manual = await db.PaymentTransactions.AsNoTracking()
            .Where(t => orderCodes.Contains(t.OrderCode) && t.Type == PaymentTransactionType.Topup
                && t.Status == PaymentTransactionStatus.Approved && t.ProviderReference == null)
            .ToDictionaryAsync(t => t.OrderCode, t => t.AmountVnd, ct);

        var added = new List<PaymentException>();
        foreach (var (reference, s) in byReference.OrderBy(x => x.Value.Id))
        {
            var orderCode = s.OrderCode.ToUpperInvariant();
            if (manual.TryGetValue(orderCode, out var amount) && amount == s.AmountVnd && manual.Remove(orderCode)) continue;
            added.Add(PaymentException.Create(s.OrderCode, null, s.AmountVnd, PaymentExceptionReason.SePayMissingInSystem,
                reference, s.ReferenceCode,
                details: "Có trong sao kê SePay nhưng hệ thống chưa ghi nhận. Kiểm tra đơn nạp đã duyệt tay trước khi hoàn vào Ví."));
        }
        db.PaymentExceptions.AddRange(added);
        var run = AuditLog.Create(DailyScanAction, nameof(PaymentException), details: $"{added.Count} giao dịch thiếu");
        db.AuditLogs.Add(run);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            // Webhook vừa ghi cùng mã giao dịch: bỏ lượt này, chu kỳ quét sau tải lại.
            db.PaymentExceptions.RemoveRange(added);
            db.AuditLogs.Remove(run);
        }
    }
}

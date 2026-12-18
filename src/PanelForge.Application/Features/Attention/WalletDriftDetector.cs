using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Attention;

public sealed class WalletDriftDetector(IPanelForgeDbContext db) : IAttentionDetector
{
    public const string DailyScanAction = "WALLET_DRIFT_SCAN";

    public IReadOnlyList<AttentionKind> Kinds => [AttentionKind.WalletDrift];

    public async Task<IReadOnlyList<AttentionCandidate>> DetectAsync(AttentionScanContext ctx, CancellationToken ct)
    {
        if (!ctx.IsPlatformScan) return [];

        var cutoff = ctx.Now.AddHours(-24);
        if (await db.AuditLogs.AsNoTracking().AnyAsync(a => a.Action == DailyScanAction && a.TimestampUtc > cutoff, ct))
        {
            ctx.SkipAutoClose(Kinds);
            return [];
        }

        db.AuditLogs.Add(AuditLog.Create(DailyScanAction, nameof(ReaderWallet), timestampUtc: ctx.Now));
        await db.SaveChangesAsync(ct);

        var wallets = await db.ReaderWallets.AsNoTracking()
            .Where(w => !w.IsDeleted)
            .ToListAsync(ct);
        if (wallets.Count == 0) return [];

        // Expected balance = sum(Approved Topup + Refund) - sum(Approved wallet debits where QrImageUrl == "").
        var ledger = await db.PaymentTransactions.AsNoTracking()
            .Where(t => !t.IsDeleted
                && t.Status == PaymentTransactionStatus.Approved
                && (t.Type == PaymentTransactionType.Topup
                    || t.Type == PaymentTransactionType.Refund
                    || t.QrImageUrl == ""))
            .GroupBy(t => t.UserId)
            .Select(g => new
            {
                UserId = g.Key,
                Expected = g.Sum(t =>
                    t.Type == PaymentTransactionType.Topup || t.Type == PaymentTransactionType.Refund
                        ? t.AmountVnd
                        : -t.AmountVnd)
            })
            .ToDictionaryAsync(x => x.UserId, x => x.Expected, ct);

        var admins = await ctx.AdminsAsync(ct);
        var result = new List<AttentionCandidate>();
        foreach (var wallet in wallets)
        {
            var expected = ledger.GetValueOrDefault(wallet.UserId, 0m);
            if (wallet.BalanceVnd == expected) continue;

            var notes = admins.Select(id => Notification.Create(
                id,
                NotificationType.PaymentExceptionRecorded,
                "Lệch số dư Ví",
                $"Ví {wallet.Id} của người dùng {wallet.UserId} có số dư {wallet.BalanceVnd:N0} VNĐ, lệch so với sổ giao dịch ({expected:N0} VNĐ).")).ToList();

            result.Add(new AttentionCandidate(
                new AttentionKey(AttentionKind.WalletDrift, "ReaderWallet", wallet.Id),
                Guid.Empty,
                null,
                null,
                AttentionSeverity.Critical,
                notes));
        }

        return result;
    }
}

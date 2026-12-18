using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Attention;

/// <summary>Báo Admin khi số dư Ví khác sổ giao dịch. Chỉ báo, không tự sửa số dư.</summary>
public sealed class WalletDriftDetector(IPanelForgeDbContext db) : IAttentionDetector
{
    public IReadOnlyList<AttentionKind> Kinds => [AttentionKind.WalletDrift];

    public async Task<IReadOnlyList<AttentionCandidate>> DetectAsync(AttentionScanContext ctx, CancellationToken ct)
    {
        if (!ctx.IsPlatformScan) return [];

        // Sổ = nạp + hoàn − khoản trừ thẳng từ Ví (QrImageUrl rỗng), giống lịch sử Ví của GetMyWallet.
        // Đọc số dư và sổ trong một câu lệnh để giao dịch lưu xen giữa không thành lệch giả.
        // ponytail: cộng lại toàn bộ sổ mỗi lượt quét; khi số Ví lớn thì chuyển sang chạy mỗi ngày.
        var approved = db.PaymentTransactions.Where(t => !t.IsDeleted && t.Status == PaymentTransactionStatus.Approved);
        var wallets = await db.ReaderWallets.AsNoTracking().Where(w => !w.IsDeleted)
            .Select(w => new
            {
                w.Id,
                w.UserId,
                w.BalanceVnd,
                Ledger = approved.Where(t => t.UserId == w.UserId
                        && (t.Type == PaymentTransactionType.Topup || t.Type == PaymentTransactionType.Refund || t.QrImageUrl == ""))
                    .Sum(t => t.Type == PaymentTransactionType.Topup || t.Type == PaymentTransactionType.Refund ? t.AmountVnd : -t.AmountVnd),
                LegacyVip = approved.Where(t => t.UserId == w.UserId
                        && t.Type == PaymentTransactionType.VipSubscription && t.QrImageUrl != "")
                    .Sum(t => t.AmountVnd)
            })
            // Đơn VIP cũ trả bằng QR: trước OPS-11 mở VIP, sau đó cộng vào Ví; dữ liệu không phân biệt được.
            .Where(w => w.BalanceVnd != w.Ledger && w.BalanceVnd != w.Ledger + w.LegacyVip)
            .ToListAsync(ct);
        if (wallets.Count == 0) return [];

        var admins = await ctx.AdminsAsync(ct);
        return wallets.Select(w => new AttentionCandidate(
            new AttentionKey(AttentionKind.WalletDrift, nameof(ReaderWallet), w.Id),
            Guid.Empty, null, null, AttentionSeverity.Critical,
            admins.Select(id => Notification.Create(id, NotificationType.PaymentExceptionRecorded,
                "Lệch số dư Ví",
                $"Ví của người dùng {w.UserId} có {w.BalanceVnd:N0} VNĐ, sổ giao dịch là {w.Ledger:N0} VNĐ.")).ToList())).ToList();
    }
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Payments.Queries.GetMyWalletOrders;

/// <summary>
/// Đơn nạp / hoàn tiền vào Ví của chính độc giả, mọi trạng thái (Mobile M10 "Lịch sử nạp").
/// Khác GET /api/wallet/me (chỉ giao dịch đã làm đổi số dư): có cả đơn đang chờ, bị từ chối, hết hạn.
/// </summary>
public sealed record GetMyWalletOrdersQuery(Guid UserId, int Take = 200) : IRequest<Result<IReadOnlyList<WalletOrderDto>>>;

/// <param name="Channel">VietQR | GooglePlay | Admin (hoàn tiền / Admin cộng tay).</param>
/// <param name="ExpiresAt">Hạn thanh toán của đơn VietQR đang chờ (15 phút từ lúc tạo); null với kênh khác.</param>
public sealed record WalletOrderDto(
    string OrderCode,
    string Type,
    int AmountVnd,
    string Status,
    string Channel,
    DateTime CreatedAt,
    DateTime? ConfirmedAt,
    DateTime? ExpiresAt,
    string? RejectionReason,
    string? QrCodeUrl,
    string? BankBin,
    string? AccountNumber,
    string? AccountName,
    string? TransferContent);

public sealed class GetMyWalletOrdersQueryHandler
    : IRequestHandler<GetMyWalletOrdersQuery, Result<IReadOnlyList<WalletOrderDto>>>
{
    /// <summary>Trùng cửa sổ dùng lại đơn Pending của CreateTopupCommand.</summary>
    public static readonly TimeSpan PendingValidFor = TimeSpan.FromMinutes(15);

    private readonly IPanelForgeDbContext _db;

    public GetMyWalletOrdersQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<WalletOrderDto>>> Handle(GetMyWalletOrdersQuery q, CancellationToken ct)
    {
        var take = Math.Clamp(q.Take, 1, 500);
        var rows = await _db.PaymentTransactions
            .AsNoTracking()
            .Where(t => t.UserId == q.UserId && !t.IsDeleted
                        && (t.Type == PaymentTransactionType.Topup || t.Type == PaymentTransactionType.Refund))
            .OrderByDescending(t => t.CreatedAt)
            .Take(take)
            .Select(t => new
            {
                t.OrderCode,
                t.Type,
                t.AmountVnd,
                t.Status,
                t.BankBin,
                t.QrImageUrl,
                t.BankAccountNo,
                t.BankAccountName,
                t.CreatedAt,
                t.ConfirmedAt,
                t.RejectionReason,
            })
            .ToListAsync(ct);

        var result = rows.Select(t =>
        {
            var channel = t.Type == PaymentTransactionType.Refund ? "Admin"
                : t.BankBin == "GOOGLE_PLAY" ? "GooglePlay"
                : string.IsNullOrEmpty(t.QrImageUrl) ? "Admin"
                : "VietQR";
            var isVietQr = channel == "VietQR";
            var pending = t.Status == PaymentTransactionStatus.Pending;
            return new WalletOrderDto(
                OrderCode: t.OrderCode,
                Type: t.Type.ToString(),
                AmountVnd: (int)t.AmountVnd,
                Status: t.Status.ToString(),
                Channel: channel,
                CreatedAt: t.CreatedAt,
                ConfirmedAt: t.ConfirmedAt,
                ExpiresAt: isVietQr && pending ? t.CreatedAt.Add(PendingValidFor) : null,
                RejectionReason: t.RejectionReason,
                // Thông tin chuyển khoản chỉ cần để tiếp tục thanh toán đơn đang chờ.
                QrCodeUrl: isVietQr && pending ? t.QrImageUrl : null,
                BankBin: isVietQr && pending ? t.BankBin : null,
                AccountNumber: isVietQr && pending ? t.BankAccountNo : null,
                AccountName: isVietQr && pending ? t.BankAccountName : null,
                TransferContent: isVietQr && pending ? t.OrderCode : null);
        }).ToList();

        return Result<IReadOnlyList<WalletOrderDto>>.Success(result);
    }
}

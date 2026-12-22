using System.Security.Cryptography;
using System.Text;
using PanelForge.Domain.Entities.Workflow;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;
using PanelForge.Application.Features.Notifications.Reader;

namespace PanelForge.Application.Features.Payments.Commands.VerifyGooglePlayPurchase;

/// <summary>
/// Bảng SKU gói nạp Ví trên Google Play Console (Consumable In-App Products).
/// Giá trị VNĐ do Backend quyết định tuyệt đối — không tin số tiền client gửi lên.
/// </summary>
public static class GooglePlayProductCatalog
{
    private static readonly Dictionary<string, int> Products = new(StringComparer.OrdinalIgnoreCase)
    {
        ["panelforge_topup_10k"] = 10_000,
        ["panelforge_topup_20k"] = 20_000,
        ["panelforge_topup_50k"] = 50_000,
        ["panelforge_topup_100k"] = 100_000,
        ["panelforge_topup_200k"] = 200_000,
        ["panelforge_topup_500k"] = 500_000,
    };

    public static bool TryGetAmountVnd(string? productId, out int amountVnd)
    {
        if (string.IsNullOrWhiteSpace(productId))
        {
            amountVnd = 0;
            return false;
        }
        return Products.TryGetValue(productId.Trim(), out amountVnd);
    }

    public static IReadOnlyDictionary<string, int> All => Products;
}

public sealed record VerifyGooglePlayPurchaseRequest(
    string ProductId,
    string PurchaseToken,
    string? PackageName = null);

public sealed record VerifyGooglePlayPurchaseResponse(
    bool Success,
    int BalanceVnd,
    int CreditedVnd,
    string OrderCode,
    bool AlreadyProcessed,
    string Message);

public sealed record VerifyGooglePlayPurchaseCommand(
    Guid UserId,
    string ProductId,
    string PurchaseToken,
    string? PackageName = null)
    : IRequest<Result<VerifyGooglePlayPurchaseResponse>>;

public sealed class VerifyGooglePlayPurchaseCommandHandler
    : IRequestHandler<VerifyGooglePlayPurchaseCommand, Result<VerifyGooglePlayPurchaseResponse>>
{
    private const string ExpectedPackageName = "com.panelforge.reader";
    private readonly IPanelForgeDbContext _db;
    private readonly IGooglePlayPurchaseVerifier _verifier;

    public VerifyGooglePlayPurchaseCommandHandler(IPanelForgeDbContext db, IGooglePlayPurchaseVerifier verifier)
    {
        _db = db;
        _verifier = verifier;
    }

    public async Task<Result<VerifyGooglePlayPurchaseResponse>> Handle(
        VerifyGooglePlayPurchaseCommand command,
        CancellationToken ct)
    {
        if (!GooglePlayProductCatalog.TryGetAmountVnd(command.ProductId, out var amountVnd))
            return Result<VerifyGooglePlayPurchaseResponse>.Failure(
                $"Gói nạp '{command.ProductId}' không hợp lệ trên hệ thống.",
                ResultErrorCodes.Validation);

        var token = command.PurchaseToken?.Trim() ?? string.Empty;
        if (token.Length < 12)
            return Result<VerifyGooglePlayPurchaseResponse>.Failure(
                "Mã xác thực giao dịch Google Play (purchaseToken) không hợp lệ.",
                ResultErrorCodes.Validation);

        if (!string.IsNullOrWhiteSpace(command.PackageName)
            && !string.Equals(command.PackageName.Trim(), ExpectedPackageName, StringComparison.Ordinal))
        {
            return Result<VerifyGooglePlayPurchaseResponse>.Failure(
                "Package name không khớp ứng dụng PanelForge trên Google Play.",
                ResultErrorCodes.Validation);
        }

        // Idempotency key: mã hóa SHA-256 purchaseToken thành OrderCode duy nhất để chống cộng trùng
        var orderCode = BuildOrderCode(token);
        var existing = await _db.PaymentTransactions
            .FirstOrDefaultAsync(t => t.OrderCode == orderCode && !t.IsDeleted, ct);

        var wallet = await _db.ReaderWallets
            .FirstOrDefaultAsync(w => w.UserId == command.UserId && !w.IsDeleted, ct);

        if (existing is not null && existing.UserId != command.UserId)
            return Result<VerifyGooglePlayPurchaseResponse>.Failure(
                "Giao dịch Google Play này đã được sử dụng cho tài khoản khác.",
                ResultErrorCodes.Conflict);

        var check = await _verifier.VerifyProductPurchaseAsync(
            ExpectedPackageName, command.ProductId.Trim(), token, ct);
        if (check.Status == GooglePlayPurchaseStatus.Canceled)
        {
            var reference = $"google-void:{orderCode}";
            if (!await _db.PaymentExceptions.AnyAsync(e => e.ProviderReference == reference, ct))
            {
                var amount = existing?.AmountVnd ?? amountVnd;
                _db.PaymentExceptions.Add(PaymentException.Create(orderCode, command.UserId, amount,
                    PaymentExceptionReason.PlayVoided, reference, details: check.GoogleOrderId));
                _db.Notifications.Add(Notification.PaymentUnderReview(command.UserId, orderCode, amount));
                await _db.SaveChangesAsync(ct);
            }
            return Result<VerifyGooglePlayPurchaseResponse>.Failure("Giao dịch Google Play đã bị hủy hoặc hoàn tiền.", ResultErrorCodes.Validation);
        }

        if (existing is not null)
        {
            return Result<VerifyGooglePlayPurchaseResponse>.Success(
                new VerifyGooglePlayPurchaseResponse(
                    Success: true,
                    BalanceVnd: (int)(wallet?.BalanceVnd ?? 0m),
                    CreditedVnd: 0,
                    OrderCode: existing.OrderCode,
                    AlreadyProcessed: true,
                    Message: "Giao dịch Google Play này đã được ghi nhận trước đó."));
        }

        if (check.Status != GooglePlayPurchaseStatus.Purchased)
        {
            var code = check.Status is GooglePlayPurchaseStatus.Unavailable or GooglePlayPurchaseStatus.NotConfigured
                ? ResultErrorCodes.PaymentProviderUnavailable
                : ResultErrorCodes.Validation;
            return Result<VerifyGooglePlayPurchaseResponse>.Failure(
                check.ErrorMessage ?? "Google Play không xác nhận giao dịch này.", code);
        }

        if (wallet is null)
        {
            wallet = ReaderWallet.Create(command.UserId, 0m);
            _db.ReaderWallets.Add(wallet);
        }

        var tx = PaymentTransaction.Create(
            userId: command.UserId,
            orderCode: orderCode,
            type: PaymentTransactionType.Topup,
            amountVnd: amountVnd,
            qrImageUrl: string.Empty,
            bankBin: "GOOGLE_PLAY",
            bankAccountNo: command.ProductId.Trim(),
            bankAccountName: "Google Play Billing");
        tx.Approve(command.UserId, DateTime.UtcNow);
        _db.PaymentTransactions.Add(tx);
        if (ReaderNotifications.ForWallet(tx) is { } notice) _db.Notifications.Add(notice); // TASK-43

        wallet.AddBalance(amountVnd);

        _db.AuditLogs.Add(AuditLog.Create(
            action: "GOOGLE_PLAY_TOPUP",
            entityName: "PaymentTransaction",
            entityId: tx.Id.ToString(),
            userId: command.UserId,
            details: $"Nạp {amountVnd:N0} VNĐ qua Google Play Billing ({command.ProductId}, mã {orderCode}, Google order {check.GoogleOrderId ?? "—"})."));

        await _db.SaveChangesAsync(ct);

        return Result<VerifyGooglePlayPurchaseResponse>.Success(
            new VerifyGooglePlayPurchaseResponse(
                Success: true,
                BalanceVnd: (int)wallet.BalanceVnd,
                CreditedVnd: amountVnd,
                OrderCode: orderCode,
                AlreadyProcessed: false,
                Message: $"Đã nạp thành công {amountVnd:N0} VNĐ vào Ví qua Google Play."));
    }

    internal static string BuildOrderCode(string purchaseToken)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(purchaseToken));
        return "GP" + Convert.ToHexString(hash)[..16];
    }
}

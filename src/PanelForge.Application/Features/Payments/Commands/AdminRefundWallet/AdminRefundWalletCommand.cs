using PanelForge.Domain.Entities.Workflow;
using System.Security.Cryptography;
using System.Text;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;
using PanelForge.Application.Features.Notifications.Reader;

namespace PanelForge.Application.Features.Payments.Commands.AdminRefundWallet;

/// <param name="IdempotencyKey">Khoá chống gửi lặp do client sinh; bỏ trống thì khoá lấy từ nội dung yêu cầu.</param>
public sealed record AdminRefundWalletRequest(
    int AmountVnd,
    string Reason,
    string? ReferenceOrderCode = null,
    Guid? PaymentExceptionId = null,
    string? IdempotencyKey = null);

public sealed record AdminRefundWalletResponse(
    string RefundOrderCode,
    int NewBalanceVnd,
    string Message);

public sealed record AdminRefundWalletCommand(
    Guid AdminUserId,
    Guid TargetUserId,
    int AmountVnd,
    string Reason,
    string? ReferenceOrderCode = null,
    Guid? PaymentExceptionId = null,
    string? IdempotencyKey = null)
    : IRequest<Result<AdminRefundWalletResponse>>;

/// <summary>
/// TASK-85: hoàn tiền phải gắn với một đơn đã duyệt hoặc một ngoại lệ tiền vào của đúng user, không vượt số tiền còn hoàn được.
/// Mã hoàn tiền suy ra từ khoá chống lặp và nằm trên unique index <c>ix_payment_transactions_order_code</c>,
/// nên gửi lại cùng yêu cầu chỉ cộng Ví một lần.
/// </summary>
public sealed class AdminRefundWalletCommandHandler
    : IRequestHandler<AdminRefundWalletCommand, Result<AdminRefundWalletResponse>>
{
    private const string AdminRefundBankBin = "ADMIN_REFUND";

    private readonly IPanelForgeDbContext _db;

    public AdminRefundWalletCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<AdminRefundWalletResponse>> Handle(AdminRefundWalletCommand command, CancellationToken ct)
    {
        if (command.AmountVnd <= 0)
            return Fail("Số tiền hoàn phải lớn hơn 0 VNĐ.", ResultErrorCodes.Validation);

        var reason = command.Reason?.Trim() ?? string.Empty;
        if (reason.Length < 5)
            return Fail("Vui lòng ghi rõ lý do hoàn tiền (tối thiểu 5 ký tự).", ResultErrorCodes.Validation);

        var referenceOrderCode = string.IsNullOrWhiteSpace(command.ReferenceOrderCode)
            ? null
            : command.ReferenceOrderCode.Trim().ToUpperInvariant();
        if (command.PaymentExceptionId is null && referenceOrderCode is null)
            return Fail("Hoàn tiền phải gắn với một mã đơn hoặc một ca ngoại lệ tiền vào.", ResultErrorCodes.Validation);

        var userExists = await _db.Users.AsNoTracking().AnyAsync(u => u.Id == command.TargetUserId, ct);
        if (!userExists)
            return Fail("Không tìm thấy người dùng cần hoàn tiền.", ResultErrorCodes.NotFound);

        var refundCode = BuildRefundCode(command, referenceOrderCode, reason);
        var replay = await _db.PaymentTransactions.AsNoTracking()
            .AnyAsync(t => t.OrderCode == refundCode && t.UserId == command.TargetUserId, ct);
        if (replay)
        {
            var balance = await _db.ReaderWallets.AsNoTracking()
                .Where(w => w.UserId == command.TargetUserId && !w.IsDeleted)
                .Select(w => w.BalanceVnd)
                .FirstOrDefaultAsync(ct);
            return Result<AdminRefundWalletResponse>.Success(new AdminRefundWalletResponse(
                refundCode, (int)balance, $"Yêu cầu này đã được hoàn trước đó (mã {refundCode}); Ví không bị cộng thêm."));
        }

        PaymentException? exception = null;
        string bankAccountRef;
        if (command.PaymentExceptionId is { } exceptionId)
        {
            exception = await _db.PaymentExceptions.FirstOrDefaultAsync(e => e.Id == exceptionId, ct);
            if (exception is null)
                return Fail("Không tìm thấy ca ngoại lệ tiền vào.", ResultErrorCodes.NotFound);
            // UserId null: tiền vào không khớp user nào (SePayMissingInSystem), Admin là người xác định chủ tiền.
            if (exception.UserId is { } owner && owner != command.TargetUserId)
                return Fail("Ca ngoại lệ này không thuộc người dùng đang hoàn tiền.", ResultErrorCodes.Validation);
            if (exception.Status == PaymentExceptionStatus.Resolved || exception.RefundOrderCode is not null)
                return Fail("Ngoại lệ này đã được hoàn tiền hoặc xử lý trước đó.", ResultErrorCodes.Conflict);
            // Webhook có thể vừa cộng đúng giao dịch này vào Ví trong lúc đối soát ghi ca thiếu: hoàn nữa là cộng hai lần.
            if (exception.AwaitsWebhook && await _db.PaymentTransactions.AsNoTracking()
                    .AnyAsync(t => t.ProviderReference == exception.ProviderReference, ct))
                return Fail("Giao dịch SePay này đã được cộng vào hệ thống, không cần hoàn.", ResultErrorCodes.Conflict);
            if (command.AmountVnd > exception.AmountVnd)
                return Fail($"Số tiền hoàn vượt số tiền của ca ngoại lệ ({exception.AmountVnd:N0} VNĐ).", ResultErrorCodes.Validation);

            // Ghi riêng mã ngoại lệ để phần hoàn này không bị trừ vào trần của đơn trùng mã (PaidTwice).
            bankAccountRef = $"EXC:{exception.Id:N}";
        }
        else
        {
            var order = await _db.PaymentTransactions.AsNoTracking()
                .FirstOrDefaultAsync(t => t.OrderCode == referenceOrderCode, ct);
            if (order is null || order.Type == PaymentTransactionType.Refund)
                return Fail("Không tìm thấy đơn cần hoàn tiền.", ResultErrorCodes.NotFound);
            if (order.UserId != command.TargetUserId)
                return Fail("Đơn này không thuộc người dùng đang hoàn tiền.", ResultErrorCodes.Validation);
            if (order.Status != PaymentTransactionStatus.Approved)
                return Fail("Chỉ hoàn tiền cho đơn đã được duyệt.", ResultErrorCodes.Validation);

            var refunded = await _db.PaymentTransactions.AsNoTracking()
                .Where(t => t.Type == PaymentTransactionType.Refund
                            && t.BankBin == AdminRefundBankBin
                            && t.BankAccountNo == referenceOrderCode
                            && t.Status == PaymentTransactionStatus.Approved)
                .SumAsync(t => t.AmountVnd, ct);
            var remaining = order.AmountVnd - refunded;
            if (command.AmountVnd > remaining)
                return Fail($"Số tiền hoàn vượt số còn hoàn được của đơn ({Math.Max(remaining, 0):N0} VNĐ).", ResultErrorCodes.Validation);

            bankAccountRef = referenceOrderCode!;
        }

        var wallet = await _db.ReaderWallets
            .FirstOrDefaultAsync(w => w.UserId == command.TargetUserId && !w.IsDeleted, ct);
        if (wallet is null)
        {
            wallet = ReaderWallet.Create(command.TargetUserId, 0m);
            _db.ReaderWallets.Add(wallet);
        }

        var tx = PaymentTransaction.Create(
            userId: command.TargetUserId,
            orderCode: refundCode,
            type: PaymentTransactionType.Refund,
            amountVnd: command.AmountVnd,
            qrImageUrl: string.Empty,
            bankBin: AdminRefundBankBin,
            bankAccountNo: bankAccountRef,
            bankAccountName: "Hoàn tiền bởi Quản trị viên");
        tx.Approve(command.AdminUserId, DateTime.UtcNow);
        _db.PaymentTransactions.Add(tx);
        if (ReaderNotifications.ForWallet(tx) is { } notice) _db.Notifications.Add(notice); // TASK-43

        wallet.AddBalance(command.AmountVnd);
        exception?.Resolve(command.AdminUserId, reason, refundCode);

        _db.AuditLogs.Add(AuditLog.Create(
            action: "ADMIN_WALLET_REFUND",
            entityName: "ReaderWallet",
            entityId: wallet.Id.ToString(),
            userId: command.AdminUserId,
            details: $"Admin hoàn {command.AmountVnd:N0} VNĐ cho user {command.TargetUserId} (mã {refundCode}, ref {bankAccountRef}): {reason}"));

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Fail("Ví hoặc ca ngoại lệ vừa được thay đổi. Hãy tải lại rồi thử lại.", ResultErrorCodes.StaleData);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            // Hai yêu cầu giống nhau cùng lúc: lần sau đụng unique mã hoàn tiền (hoặc Ví vừa được tạo).
            return Fail("Yêu cầu hoàn tiền này đang được xử lý. Hãy tải lại để xem kết quả.", ResultErrorCodes.Conflict);
        }

        return Result<AdminRefundWalletResponse>.Success(
            new AdminRefundWalletResponse(
                RefundOrderCode: refundCode,
                NewBalanceVnd: (int)wallet.BalanceVnd,
                Message: $"Đã hoàn {command.AmountVnd:N0} VNĐ vào Ví người dùng (mã {refundCode})."));
    }

    private static string BuildRefundCode(AdminRefundWalletCommand command, string? referenceOrderCode, string reason)
    {
        var key = string.IsNullOrWhiteSpace(command.IdempotencyKey)
            ? $"{command.PaymentExceptionId}|{referenceOrderCode}|{command.AmountVnd}|{reason}"
            : command.IdempotencyKey.Trim();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{command.TargetUserId}|{key}"));
        return "REF" + Convert.ToHexString(hash)[..20];
    }

    private static Result<AdminRefundWalletResponse> Fail(string message, string code)
        => Result<AdminRefundWalletResponse>.Failure(message, code);
}

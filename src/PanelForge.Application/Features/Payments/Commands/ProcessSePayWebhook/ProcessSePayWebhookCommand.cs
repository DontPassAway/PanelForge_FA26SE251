using System.Text.RegularExpressions;
using System.Text.Json;
using PanelForge.Domain.Entities.Workflow;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Payments.Common;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;
using PanelForge.Application.Features.Notifications.Reader;

namespace PanelForge.Application.Features.Payments.Commands.ProcessSePayWebhook;

/// <summary>Payload SePay gửi tới webhook khi tài khoản ngân hàng có biến động (https://docs.sepay.vn/tich-hop-webhooks.html).</summary>
public sealed record SePayWebhookPayload(
    long Id,
    string? Gateway,
    string? TransactionDate,
    string? AccountNumber,
    string? Code,
    string? Content,
    string? TransferType,
    long TransferAmount,
    long Accumulated,
    string? SubAccount,
    string? ReferenceCode,
    string? Description
);

/// <summary>Kết quả xử lý: Approved = đã tự duyệt đơn; các giá trị khác là bỏ qua (vẫn trả 200 để SePay không gửi lại).</summary>
public enum SePayWebhookOutcome
{
    Approved,
    IgnoredNotIncoming,
    IgnoredNoOrderCode,
    IgnoredOrderNotFound,
    IgnoredAlreadyProcessed,
    /// <summary>Đơn đã duyệt bởi một lần chuyển khoản khác: độc giả trả hai lần, cần đối soát và hoàn tay.</summary>
    IgnoredPaidTwice,
    IgnoredAccountMismatch,
    IgnoredAmountTooLow
}

/// <summary>
/// Tự duyệt đơn VietQR khi SePay báo có tiền vào: tìm mã đơn PFxxxxxx trong nội dung chuyển khoản,
/// đối chiếu tài khoản nhận và số tiền rồi kích hoạt quyền lợi như khi Producer duyệt tay.
/// Đơn không khớp vẫn ở Pending để Producer xử lý tay trên màn Thanh toán.
/// </summary>
public sealed record ProcessSePayWebhookCommand(SePayWebhookPayload Payload, string? RawPayload = null) : IRequest<Result<SePayWebhookOutcome>>;

public sealed partial class ProcessSePayWebhookCommandHandler
    : IRequestHandler<ProcessSePayWebhookCommand, Result<SePayWebhookOutcome>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly ILogger<ProcessSePayWebhookCommandHandler> _logger;

    public ProcessSePayWebhookCommandHandler(IPanelForgeDbContext db, ILogger<ProcessSePayWebhookCommandHandler> logger)
    {
        _db = db;
        _logger = logger;
    }

    // Mã đơn do OrderCodeGenerator sinh: PF + 6..12 chữ số (giữ tương thích mã cũ 6 chữ số).
    [GeneratedRegex(@"PF\d{6,12}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OrderCodeRegex();

    public async Task<Result<SePayWebhookOutcome>> Handle(ProcessSePayWebhookCommand command, CancellationToken ct)
    {
        var p = command.Payload;

        if (!string.Equals(p.TransferType, "in", StringComparison.OrdinalIgnoreCase))
            return Done(SePayWebhookOutcome.IgnoredNotIncoming, p);

        // Trường "code" do SePay tự nhận theo độ dài cấu hình trên SePay, có thể cắt mã (PF9559425198 → PF955942): lấy mã dài nhất.
        var orderCode = new[] { p.Code, p.Content, p.Description }
            .Select(ExtractOrderCode)
            .Where(c => c is not null)
            .MaxBy(c => c!.Length);
        var reference = SepayReference.FromId(p.Id);
        var tx = orderCode is null ? null : await _db.PaymentTransactions
            .FirstOrDefaultAsync(t => t.OrderCode == orderCode && !t.IsDeleted, ct);
        if (tx is null)
        {
            await SaveExceptionAsync(orderCode ?? string.Empty, null, p.TransferAmount, PaymentExceptionReason.Unmatched,
                reference, p.ReferenceCode, p.AccountNumber ?? p.SubAccount,
                command.RawPayload ?? JsonSerializer.Serialize(p, JsonSerializerOptions.Web), ct);
            return Done(orderCode is null ? SePayWebhookOutcome.IgnoredNoOrderCode : SePayWebhookOutcome.IgnoredOrderNotFound, p, orderCode);
        }

        // OPS-12: SePay gửi lại cùng giao dịch (cùng Id) → bỏ qua. Producer đã duyệt tay (chưa gắn mã giao dịch) → coi
        // chính lần chuyển này là tiền Producer đã thấy. Đơn đã xong bởi giao dịch khác hoặc đã bị từ chối → không cộng,
        // nhưng ghi cảnh báo để đối soát vì tiền thật đã vào tài khoản.
        // Đơn Expired vẫn được duyệt nếu tiền đã vào đúng tài khoản: độc giả đã trả tiền thật.
        orderCode = tx.OrderCode;
        var manuallyApproved = tx.Status == PaymentTransactionStatus.Approved && tx.Type == PaymentTransactionType.Topup
            && tx.ProviderReference is null;
        if (!manuallyApproved && tx.Status is not (PaymentTransactionStatus.Pending or PaymentTransactionStatus.Expired))
        {
            if (tx.ProviderReference == reference
                || (tx.Status == PaymentTransactionStatus.Approved && tx.ProviderReference is null))
                return Done(SePayWebhookOutcome.IgnoredAlreadyProcessed, p, orderCode);
            _logger.LogWarning(
                "SePay webhook {SePayId} ({Reference}) trả cho đơn {OrderCode} đã ở trạng thái {Status} (giao dịch {Existing}): cần đối soát, {Amount} VND",
                p.Id, p.ReferenceCode, orderCode, tx.Status, tx.ProviderReference, p.TransferAmount);
            await SaveExceptionAsync(orderCode, tx.UserId, p.TransferAmount, PaymentExceptionReason.PaidTwice,
                reference, p.ReferenceCode, p.AccountNumber ?? p.SubAccount,
                $"Đơn {orderCode} đã ở trạng thái {tx.Status} ({tx.ProviderReference}).", ct);
            return Result<SePayWebhookOutcome>.Success(SePayWebhookOutcome.IgnoredPaidTwice);
        }

        // Tiền phải vào đúng tài khoản ghi trên QR của đơn (chính hoặc tài khoản ảo/VA).
        if (!SameAccount(p.AccountNumber, tx.BankAccountNo) && !SameAccount(p.SubAccount, tx.BankAccountNo))
        {
            await SaveExceptionAsync(orderCode, tx.UserId, p.TransferAmount, PaymentExceptionReason.AccountMismatch,
                reference, p.ReferenceCode, p.AccountNumber ?? p.SubAccount,
                $"Chuyển vào {p.AccountNumber ?? p.SubAccount ?? "N/A"}, đơn yêu cầu {tx.BankAccountNo}.", ct);
            return Done(SePayWebhookOutcome.IgnoredAccountMismatch, p, orderCode);
        }

        if (p.TransferAmount < tx.AmountVnd)
        {
            await SaveExceptionAsync(orderCode, tx.UserId, p.TransferAmount, PaymentExceptionReason.AmountTooLow,
                reference, p.ReferenceCode, p.AccountNumber ?? p.SubAccount,
                $"Chuyển {p.TransferAmount:N0} VNĐ, đơn yêu cầu {tx.AmountVnd:N0} VNĐ.", ct);
            return Done(SePayWebhookOutcome.IgnoredAmountTooLow, p, orderCode);
        }

        // Đối soát có thể đã ghi "thiếu" trước khi webhook tới: ca đó còn mở thì vẫn cộng tiền, Admin đã xử lý rồi thì thôi.
        var recorded = await _db.PaymentExceptions.FirstOrDefaultAsync(e => e.ProviderReference == reference, ct);
        if (recorded is { AwaitsWebhook: false })
            return Done(SePayWebhookOutcome.IgnoredAlreadyProcessed, p, orderCode);

        if (manuallyApproved)
        {
            tx.LinkApprovedTopup(reference);
        }
        else
        {
            if (tx.Status == PaymentTransactionStatus.Expired) tx.Reopen();
            tx.Approve(confirmedByUserId: null, DateTime.UtcNow, reference);
            await PaymentFulfillment.GrantAsync(_db, tx, tx.WorkspaceId ?? Guid.Empty, ct);
        }
        // Hai lần gửi đến cùng lúc (hoặc Producer duyệt tay đúng lúc này): giao dịch và ví có concurrency token,
        // lần lưu sau ném DbUpdateConcurrencyException → 409 → SePay gửi lại → lần đó gặp IgnoredAlreadyProcessed.
        // provider_reference là khoá duy nhất nên cùng một giao dịch ngân hàng cũng không thể duyệt hai đơn.
        if (p.TransferAmount > tx.AmountVnd)
        {
            var excess = p.TransferAmount - tx.AmountVnd;
            RecordException(recorded, orderCode, tx.UserId, excess, PaymentExceptionReason.Overpaid, reference,
                p.ReferenceCode, p.AccountNumber ?? p.SubAccount, $"Chuyển dư {excess:N0} VNĐ.");
        }
        else
        {
            recorded?.Resolve(null, $"Webhook SePay tới sau đối soát, đã khớp đơn {orderCode}.");
        }
        await _db.SaveChangesAsync(ct);

        return Done(manuallyApproved ? SePayWebhookOutcome.IgnoredAlreadyProcessed : SePayWebhookOutcome.Approved, p, orderCode);
    }

    private static string? ExtractOrderCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = OrderCodeRegex().Match(text);
        return m.Success ? m.Value.ToUpperInvariant() : null;
    }

    private static bool SameAccount(string? a, string b) =>
        !string.IsNullOrWhiteSpace(a) && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private async Task SaveExceptionAsync(
        string orderCode,
        Guid? userId,
        decimal amountVnd,
        PaymentExceptionReason reason,
        string providerReference,
        string? bankReferenceCode,
        string? bankAccountNo,
        string details,
        CancellationToken ct)
    {
        var recorded = await _db.PaymentExceptions.FirstOrDefaultAsync(e => e.ProviderReference == providerReference, ct);
        if (recorded is { AwaitsWebhook: false }) return;

        RecordException(recorded, orderCode, userId, amountVnd, reason, providerReference, bankReferenceCode, bankAccountNo, details);
        await _db.SaveChangesAsync(ct);
    }

    private void RecordException(PaymentException? recorded, string orderCode, Guid? userId, decimal amountVnd, PaymentExceptionReason reason,
        string providerReference, string? bankReferenceCode, string? bankAccountNo, string details)
    {
        if (recorded is null)
            _db.PaymentExceptions.Add(PaymentException.Create(
                orderCode, userId, amountVnd, reason, providerReference, bankReferenceCode, bankAccountNo, details));
        else
            recorded.Reclassify(orderCode, userId, amountVnd, reason, bankAccountNo, details);
        if (userId is { } owner)
            _db.Notifications.Add(Notification.PaymentUnderReview(owner, orderCode, amountVnd));
    }

    private Result<SePayWebhookOutcome> Done(SePayWebhookOutcome outcome, SePayWebhookPayload p, string? orderCode = null)
    {
        _logger.LogInformation("SePay webhook {SePayId} ({Reference}) order {OrderCode}: {Outcome}",
            p.Id, p.ReferenceCode, orderCode, outcome);
        return Result<SePayWebhookOutcome>.Success(outcome);
    }
}

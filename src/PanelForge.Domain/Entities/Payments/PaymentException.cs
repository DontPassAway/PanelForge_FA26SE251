using PanelForge.Domain.Common;

namespace PanelForge.Domain.Entities.Payments;

public enum PaymentExceptionReason
{
    PaidTwice = 1,
    AccountMismatch = 2,
    AmountTooLow = 3,
    ReaderDispute = 4,
    SePayMissingInSystem = 5,
    Unmatched = 6,
    Overpaid = 7,
    PlayVoided = 8
}

public enum PaymentExceptionStatus
{
    Open = 1,
    Resolved = 2
}

/// <summary>
/// Tiền vào SePay không cộng được vào Ví hoặc báo lỗi giao dịch từ độc giả, chờ Admin xử lý / hoàn Ví (ADM-05).
/// </summary>
public class PaymentException : BaseEntity
{
    public string OrderCode { get; private set; } = string.Empty;
    public Guid? UserId { get; private set; }
    public decimal AmountVnd { get; private set; }
    public PaymentExceptionReason Reason { get; private set; }
    public string ProviderReference { get; private set; } = string.Empty;
    public string? BankReferenceCode { get; private set; }
    public string? BankAccountNo { get; private set; }
    public string? Details { get; private set; }
    public PaymentExceptionStatus Status { get; private set; } = PaymentExceptionStatus.Open;
    public DateTime? ResolvedAt { get; private set; }
    public Guid? ResolvedByUserId { get; private set; }
    public string? ResolutionNote { get; private set; }
    public string? RefundOrderCode { get; private set; }

    private PaymentException() { }

    public static PaymentException Create(
        string orderCode,
        Guid? userId,
        decimal amountVnd,
        PaymentExceptionReason reason,
        string providerReference,
        string? bankReferenceCode = null,
        string? bankAccountNo = null,
        string? details = null)
    {
        var now = DateTime.UtcNow;
        return new PaymentException
        {
            OrderCode = orderCode.Trim(),
            UserId = userId,
            AmountVnd = amountVnd,
            Reason = reason,
            ProviderReference = providerReference.Trim(),
            BankReferenceCode = string.IsNullOrWhiteSpace(bankReferenceCode) ? null : bankReferenceCode.Trim(),
            BankAccountNo = string.IsNullOrWhiteSpace(bankAccountNo) ? null : bankAccountNo.Trim(),
            Details = string.IsNullOrWhiteSpace(details) ? null : details.Trim(),
            Status = PaymentExceptionStatus.Open,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    /// <summary>Ca do đối soát ghi trước khi webhook SePay của cùng giao dịch tới; webhook tới sau vẫn phải được xử lý.</summary>
    public bool AwaitsWebhook => Status == PaymentExceptionStatus.Open && Reason == PaymentExceptionReason.SePayMissingInSystem;

    public void Reclassify(string orderCode, Guid? userId, decimal amountVnd, PaymentExceptionReason reason,
        string? bankAccountNo, string? details)
    {
        if (!AwaitsWebhook)
            throw new InvalidOperationException("Chỉ phân loại lại ca đối soát đang chờ webhook.");

        OrderCode = orderCode.Trim();
        UserId = userId;
        AmountVnd = amountVnd;
        Reason = reason;
        BankAccountNo = string.IsNullOrWhiteSpace(bankAccountNo) ? null : bankAccountNo.Trim();
        Details = string.IsNullOrWhiteSpace(details) ? null : details.Trim();
        UpdatedAt = DateTime.UtcNow;
    }

    /// <param name="adminUserId">null khi hệ thống tự đóng (webhook tới sau đã cộng tiền).</param>
    public void Resolve(Guid? adminUserId, string? note, string? refundOrderCode = null)
    {
        if (Status == PaymentExceptionStatus.Resolved)
            throw new InvalidOperationException("Ngoại lệ này đã được xử lý.");

        var now = DateTime.UtcNow;
        Status = PaymentExceptionStatus.Resolved;
        ResolvedAt = now;
        ResolvedByUserId = adminUserId;
        ResolutionNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        RefundOrderCode = string.IsNullOrWhiteSpace(refundOrderCode) ? null : refundOrderCode.Trim();
        UpdatedAt = now;
    }
}

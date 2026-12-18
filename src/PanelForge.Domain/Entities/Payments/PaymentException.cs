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

    public void Resolve(Guid adminUserId, string? note, string? refundOrderCode = null)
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

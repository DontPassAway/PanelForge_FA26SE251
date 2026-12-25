using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Workflow;

/// <summary>
/// Thông báo trong ứng dụng gửi tới một người dùng (UC-14). Được ghi cùng lần lưu với thay đổi gây ra nó
/// nên không bao giờ có việc được giao mà thiếu thông báo (BR-14, BR-18).
/// </summary>
public class Notification : BaseEntity
{
    public Guid UserId { get; private set; }
    public NotificationType Type { get; private set; }
    public string Title { get; private set; } = default!;
    public string Message { get; private set; } = default!;
    public Guid? AssignmentId { get; private set; }
    public Guid? ChapterId { get; private set; }

    /// <summary>Thông báo Series Bible (concept, góp ý concept, Canon): để client mở đúng màn Bible của series.</summary>
    public Guid? SeriesId { get; private set; }
    public Guid? BibleEntryId { get; private set; }
    public DateTime? ReadAt { get; private set; }

    /// <summary>Ngôn ngữ ấn bản (thông báo Tập mới) để app mở đúng bản đọc.</summary>
    public string? Language { get; private set; }

    /// <summary>Mã đơn Ví (thông báo giao dịch) để app mở đúng đơn trong Lịch sử nạp.</summary>
    public string? OrderCode { get; private set; }

    /// <summary>Số tiền của giao dịch Ví (VND).</summary>
    public decimal? AmountVnd { get; private set; }

    /// <summary>Lúc đã xử lý push (đã gửi, hoặc bỏ qua vì tùy chọn / không có thiết bị / quá cũ); null = chưa xử lý.</summary>
    public DateTime? PushHandledAt { get; private set; }

    private Notification() { }

    public static Notification TopupCredited(Guid userId, string orderCode, decimal amount) =>
        Create(userId, NotificationType.WalletTopupCredited, "Nạp Ví thành công",
            $"Đã cộng {amount:N0} VNĐ vào Ví cho đơn {orderCode}.");

    public static Notification PaymentUnderReview(Guid userId, string orderCode, decimal amount) =>
        Create(userId, NotificationType.PaymentExceptionRecorded, "Giao dịch cần đối soát",
            $"Đã ghi nhận ngoại lệ {amount:N0} VNĐ cho đơn {orderCode} để quản trị viên kiểm tra.");

    public static Notification Create(
        Guid userId,
        NotificationType type,
        string title,
        string message,
        Guid? assignmentId = null,
        Guid? chapterId = null,
        Guid? seriesId = null,
        Guid? bibleEntryId = null,
        string? language = null,
        string? orderCode = null,
        decimal? amountVnd = null)
    {
        if (userId == Guid.Empty) throw new ArgumentException("Thông báo phải có người nhận.", nameof(userId));
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        return new Notification
        {
            UserId = userId,
            Type = type,
            Title = title.Trim(),
            Message = message.Trim(),
            AssignmentId = assignmentId,
            ChapterId = chapterId,
            SeriesId = seriesId,
            BibleEntryId = bibleEntryId,
            Language = string.IsNullOrWhiteSpace(language) ? null : language.Trim().ToLowerInvariant(),
            OrderCode = string.IsNullOrWhiteSpace(orderCode) ? null : orderCode.Trim(),
            AmountVnd = amountVnd,
            CreatedAt = DateTime.UtcNow
        };
    }

    /// <summary>Idempotent: đánh dấu đã xử lý push một lần.</summary>
    public void MarkPushHandled(DateTime at) => PushHandledAt ??= at;

    /// <summary>Gộp sự kiện mới vào thông báo chưa đọc: thay nội dung, đưa lên đầu danh sách (MK-5, MK-7).</summary>
    public void Refresh(string title, string message, DateTime now)
    {
        if (ReadAt is not null) throw new InvalidOperationException("Thông báo đã đọc thì tạo thông báo mới, không gộp.");
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Title = title.Trim();
        Message = message.Trim();
        CreatedAt = now;
    }

    /// <summary>Idempotent: giữ nguyên thời điểm đọc đầu tiên.</summary>
    public void MarkRead() => ReadAt ??= DateTime.UtcNow;

    /// <summary>Đưa về chưa đọc để người nhận xem lại sau.</summary>
    public void MarkUnread() => ReadAt = null;

    /// <summary>Bỏ vào thùng rác (soft-delete của BaseEntity); khôi phục được bằng <see cref="Restore"/>.</summary>
    public void MoveToTrash()
    {
        if (IsDeleted) return;
        IsDeleted = true;
        DeletedAt = DateTime.UtcNow;
    }

    public void Restore()
    {
        IsDeleted = false;
        DeletedAt = null;
        DeletedBy = null;
    }
}

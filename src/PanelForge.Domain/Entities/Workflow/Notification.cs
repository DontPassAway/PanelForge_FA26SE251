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

    private Notification() { }

    public static Notification Create(
        Guid userId,
        NotificationType type,
        string title,
        string message,
        Guid? assignmentId = null,
        Guid? chapterId = null,
        Guid? seriesId = null,
        Guid? bibleEntryId = null)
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
            CreatedAt = DateTime.UtcNow
        };
    }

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

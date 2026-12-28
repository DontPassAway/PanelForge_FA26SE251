using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Workflow;

/// <summary>SWS-D19: hàng đợi thông báo nhắc việc không gấp (Warning/Info), gom gửi một lần mỗi sáng theo giờ Studio.</summary>
public sealed class AttentionDigestEntry
{
    public Guid Id { get; private set; }
    public Guid WorkspaceId { get; private set; }
    public Guid UserId { get; private set; }
    public AttentionKind Kind { get; private set; }
    public string Title { get; private set; } = null!;
    public string Message { get; private set; } = null!;
    public Guid? ChapterId { get; private set; }
    public Guid? SeriesId { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? SentAt { get; private set; }

    private AttentionDigestEntry() { }

    public static AttentionDigestEntry Create(
        Guid workspaceId,
        Guid userId,
        AttentionKind kind,
        string title,
        string message,
        Guid? chapterId,
        Guid? seriesId,
        DateTime nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        return new AttentionDigestEntry
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            UserId = userId,
            Kind = kind,
            Title = title.Trim(),
            Message = message.Trim(),
            ChapterId = chapterId,
            SeriesId = seriesId,
            CreatedAt = nowUtc
        };
    }

    public void MarkSent(DateTime sentAtUtc) => SentAt ??= sentAtUtc;
}

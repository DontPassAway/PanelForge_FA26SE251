using PanelForge.Domain.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Domain.Entities.Workflow;

public sealed class AttentionItem
{
    public Guid Id { get; private set; }
    /// <summary>Studio workspace id, or <see cref="Guid.Empty"/> for platform-level items (payments, wallets).</summary>
    public Guid WorkspaceId { get; private set; }
    public Guid? SeriesId { get; private set; }
    public Guid? ChapterId { get; private set; }
    public AttentionKind Kind { get; private set; }
    public string SubjectType { get; private set; } = null!;
    public Guid SubjectId { get; private set; }
    public AttentionSeverity Severity { get; private set; }
    public DateTime DetectedAt { get; private set; }
    public DateTime LastNotifiedAt { get; private set; }
    public int NotifyCount { get; private set; }
    public DateTime? ResolvedAt { get; private set; }
    public Guid? ResolvedByUserId { get; private set; }
    public string? Resolution { get; private set; }

    private AttentionItem() { }

    public static AttentionItem Open(Guid workspaceId, Guid? seriesId, Guid? chapterId, AttentionKind kind,
        string subjectType, Guid subjectId, AttentionSeverity severity, DateTime now) => new()
    {
        Id = Guid.NewGuid(), WorkspaceId = workspaceId, SeriesId = seriesId, ChapterId = chapterId,
        Kind = kind, SubjectType = subjectType, SubjectId = subjectId, Severity = severity, DetectedAt = now, LastNotifiedAt = now
    };

    public void MarkNotified(DateTime now)
    {
        RequireOpen();
        LastNotifiedAt = now;
        NotifyCount++;
    }

    public void Resolve(Guid userId, string resolution, DateTime now)
    {
        RequireOpen();
        if (string.IsNullOrWhiteSpace(resolution) || resolution.Trim().Length > 200)
            throw new DomainException("Resolution must contain 1–200 characters.");
        ResolvedAt = now;
        ResolvedByUserId = userId;
        Resolution = resolution.Trim();
    }

    public void AutoClose(DateTime now)
    {
        RequireOpen();
        ResolvedAt = now;
        Resolution = "auto";
    }

    private void RequireOpen()
    {
        if (ResolvedAt.HasValue) throw new DomainException("Attention item is already resolved.");
    }
}
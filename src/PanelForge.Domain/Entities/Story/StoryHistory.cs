using System.ComponentModel.DataAnnotations;

namespace PanelForge.Domain.Entities.Story;

public enum StoryTargetType { Arc, Thread, Fact, Summary, Chapter }

public sealed class StoryRevision
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid SeriesId { get; private set; }
    public StoryTargetType TargetType { get; private set; }
    public Guid TargetId { get; private set; }
    public string SnapshotJson { get; private set; }
    public Guid ChangedBy { get; private set; }
    public DateTime ChangedAt { get; private set; } = DateTime.UtcNow;
    public string? Reason { get; private set; }
    public Guid? RevertOfRevisionId { get; private set; }

    public StoryRevision(Guid seriesId, StoryTargetType targetType, Guid targetId, string snapshotJson,
        Guid changedBy, string? reason, Guid? revertOfRevisionId)
    {
        SeriesId = seriesId;
        TargetType = targetType;
        TargetId = targetId;
        SnapshotJson = snapshotJson;
        ChangedBy = changedBy;
        Reason = reason;
        RevertOfRevisionId = revertOfRevisionId;
    }
}

public sealed class StoryComment
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid SeriesId { get; private set; }
    public StoryTargetType TargetType { get; private set; }
    public Guid TargetId { get; private set; }
    public Guid? ParentCommentId { get; private set; }
    [MaxLength(2000)]
    public string Body { get; private set; }
    public Guid AuthorId { get; private set; }
    public DateTime CreatedAt { get; private set; } = DateTime.UtcNow;
    public DateTime? ResolvedAt { get; private set; }
    public Guid? ResolvedBy { get; private set; }

    public StoryComment(Guid seriesId, StoryTargetType targetType, Guid targetId, Guid? parentCommentId, string body, Guid authorId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(body);
        if (body.Length > 2000) throw new ArgumentException("Comment exceeds 2000 characters.");
        SeriesId = seriesId;
        TargetType = targetType;
        TargetId = targetId;
        ParentCommentId = parentCommentId;
        Body = body.Trim();
        AuthorId = authorId;
    }

    public void Resolve(Guid userId)
    {
        ResolvedAt ??= DateTime.UtcNow;
        ResolvedBy ??= userId;
    }
}

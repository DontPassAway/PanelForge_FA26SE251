using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Story.Models;

public record StoryArcDto(
    Guid Id,
    string Title,
    int Order,
    string? Goal,
    StoryArcStatus Status,
    string? ReopenReason,
    uint RowVersion,
    IReadOnlyList<Guid> ChapterIds)
{
    public static StoryArcDto From(StoryArc arc, IReadOnlyList<Guid> chapterIds) =>
        new(arc.Id, arc.Title, arc.Order, arc.Goal, arc.Status, arc.ReopenReason, arc.RowVersion, chapterIds);
}

public sealed record StoryChapterDto(
    Guid Id,
    decimal ChapterNumber,
    string? Title,
    ChapterStatus Status,
    ScriptStatus ScriptStatus,
    int? InStoryOrder,
    string? StoryTimeLabel,
    IReadOnlyList<Guid> ArcIds,
    uint RowVersion, ChapterSummaryDto? Summary = null)
{
    public static StoryChapterDto From(Chapter c, IReadOnlyList<Guid> arcIds) =>
        new(c.Id, c.ChapterNumber, c.Title, c.Status, c.ScriptStatus, c.InStoryOrder, c.StoryTimeLabel, arcIds, c.RowVersion);
}

public sealed record StoryOutlineDto(Guid SeriesId, IReadOnlyList<StoryArcDto> Arcs, IReadOnlyList<StoryChapterDto> Chapters);

public sealed record StoryArcOrderItem(Guid ArcId, uint RowVersion);

public sealed record ChapterSummaryDto(Guid ChapterId, Guid ScriptVersionId, string Text, ChapterSummarySource Source,
    bool IsStale, Guid UpdatedBy, DateTime UpdatedAt, uint RowVersion)
{
    public static ChapterSummaryDto From(ChapterSummary s, Chapter chapter) =>
        new(s.ChapterId, s.ScriptVersionId, s.Text, s.Source,
            chapter.ScriptStatus != ScriptStatus.Frozen || chapter.FrozenScriptVersionId != s.ScriptVersionId,
            s.UpdatedBy, s.UpdatedAt, s.RowVersion);
}

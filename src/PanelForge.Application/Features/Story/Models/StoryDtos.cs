using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Story.Models;

public sealed record StoryArcDto(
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
    uint RowVersion)
{
    public static StoryChapterDto From(Chapter c, IReadOnlyList<Guid> arcIds) =>
        new(c.Id, c.ChapterNumber, c.Title, c.Status, c.ScriptStatus, c.InStoryOrder, c.StoryTimeLabel, arcIds, c.RowVersion);
}

public sealed record StoryOutlineDto(Guid SeriesId, IReadOnlyList<StoryArcDto> Arcs, IReadOnlyList<StoryChapterDto> Chapters);

public sealed record StoryArcOrderItem(Guid ArcId, uint RowVersion);

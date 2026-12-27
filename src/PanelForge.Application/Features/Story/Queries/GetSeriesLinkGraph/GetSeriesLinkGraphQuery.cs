using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Story.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Story.Queries.GetSeriesLinkGraph;

public sealed record LinkGraphArcDto(Guid Id, string Title, int Order, StoryArcStatus Status, IReadOnlyList<Guid> ChapterIds);

public sealed record LinkGraphChapterDto(
    Guid Id, decimal ChapterNumber, string? Title, ChapterStatus Status, ScriptStatus ScriptStatus, IReadOnlyList<Guid> ArcIds);

public sealed record LinkGraphBeatDto(PlotBeatKind BeatKind, Guid ChapterId);

public sealed record LinkGraphThreadDto(
    Guid Id, string Title, PlotThreadKind Kind, PlotThreadStatus Status, decimal? PlannedPayoffChapter,
    IReadOnlyList<LinkGraphBeatDto> Beats, IReadOnlyList<Guid> BibleEntryIds);

public sealed record LinkGraphEntryDto(
    Guid Id, string Name, BibleEntryCategory Category, BibleRevisionStatus CanonStatus,
    IReadOnlyList<Guid> ThreadIds, IReadOnlyList<Guid> ChapterIds);

public sealed record SeriesLinkGraphDto(
    Guid SeriesId,
    IReadOnlyList<LinkGraphArcDto> Arcs,
    IReadOnlyList<LinkGraphChapterDto> Chapters,
    IReadOnlyList<LinkGraphThreadDto> Threads,
    IReadOnlyList<LinkGraphEntryDto> BibleEntries);

/// <summary>
/// MIG-13: bảng Liên kết của Series: arc, chương, tuyến (dấu mốc còn hiệu lực), mục Bible có ít nhất một liên kết
/// (qua tuyến hoặc ChapterBibleBinding). Chỉ vai sản xuất trong Series và Producer của Studio; Publisher → 403.
/// </summary>
public sealed record GetSeriesLinkGraphQuery(Guid SeriesId, Guid UserId) : IRequest<Result<SeriesLinkGraphDto>>;

public sealed class GetSeriesLinkGraphQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<GetSeriesLinkGraphQuery, Result<SeriesLinkGraphDto>>
{
    private static readonly WorkspaceRole[] Readers =
        [WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Artist, WorkspaceRole.Letterer, WorkspaceRole.Editor];

    public async Task<Result<SeriesLinkGraphDto>> Handle(GetSeriesLinkGraphQuery q, CancellationToken ct)
    {
        if (!await auth.HasSeriesReadRoleAsync(q.UserId, q.SeriesId, Readers, ct))
            return StoryAccess.Forbidden<SeriesLinkGraphDto>("Chỉ thành viên sản xuất của Series xem bảng Liên kết.");

        var arcs = await db.StoryArcs.AsNoTracking()
            .Where(a => a.SeriesId == q.SeriesId).OrderBy(a => a.Order).ThenBy(a => a.CreatedAt).ToListAsync(ct);
        var chapters = await db.Chapters.AsNoTracking()
            .Where(c => c.SeriesId == q.SeriesId && c.Status != ChapterStatus.Archived)
            .OrderBy(c => c.ChapterNumber).ToListAsync(ct);
        var chapterIds = chapters.Select(c => c.Id).ToList();
        var arcLinks = await db.StoryArcChapters.AsNoTracking()
            .Where(l => chapterIds.Contains(l.ChapterId) && db.StoryArcs.Any(a => a.Id == l.StoryArcId && a.SeriesId == q.SeriesId))
            .ToListAsync(ct);
        var threads = await db.PlotThreads.AsNoTracking().Include(t => t.Beats)
            .Where(t => t.SeriesId == q.SeriesId).OrderBy(t => t.CreatedAt).ToListAsync(ct);
        var threadIds = threads.Select(t => t.Id).ToList();
        var threadEntries = await db.PlotThreadEntryLinks.AsNoTracking()
            .Where(l => threadIds.Contains(l.ThreadId)).ToListAsync(ct);
        var bindings = await db.ChapterBibleBindings.AsNoTracking()
            .Where(b => chapterIds.Contains(b.ChapterId))
            .Select(b => new { b.ChapterId, b.BibleEntryId }).ToListAsync(ct);
        var entries = await BibleEntrySummaries.LoadAsync(
            db, threadEntries.Select(l => l.BibleEntryId).Concat(bindings.Select(b => b.BibleEntryId)).ToHashSet(), ct);

        var chapterRank = chapters.Select((c, i) => (c.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var arcRank = arcs.Select((a, i) => (a.Id, i)).ToDictionary(x => x.Id, x => x.i);

        return Result<SeriesLinkGraphDto>.Success(new SeriesLinkGraphDto(
            q.SeriesId,
            arcs.Select(a => new LinkGraphArcDto(a.Id, a.Title, a.Order, a.Status,
                arcLinks.Where(l => l.StoryArcId == a.Id).OrderBy(l => chapterRank[l.ChapterId]).Select(l => l.ChapterId).ToList())).ToList(),
            chapters.Select(c => new LinkGraphChapterDto(c.Id, c.ChapterNumber, c.Title, c.Status, c.ScriptStatus,
                arcLinks.Where(l => l.ChapterId == c.Id && arcRank.ContainsKey(l.StoryArcId))
                    .OrderBy(l => arcRank[l.StoryArcId]).Select(l => l.StoryArcId).ToList())).ToList(),
            threads.Select(t => new LinkGraphThreadDto(t.Id, t.Title, t.Kind, t.Status, t.PlannedPayoffChapter,
                t.Beats.Where(b => b.IsLive).OrderBy(b => b.CreatedAt).Select(b => new LinkGraphBeatDto(b.BeatKind, b.ChapterId)).ToList(),
                threadEntries.Where(l => l.ThreadId == t.Id && entries.ContainsKey(l.BibleEntryId))
                    .Select(l => l.BibleEntryId).ToList())).ToList(),
            entries.Values.OrderBy(e => e.Category).ThenBy(e => e.Name).Select(e => new LinkGraphEntryDto(
                e.Id, e.Name, e.Category, e.CanonStatus,
                threadEntries.Where(l => l.BibleEntryId == e.Id).Select(l => l.ThreadId).ToList(),
                bindings.Where(b => b.BibleEntryId == e.Id).Select(b => b.ChapterId).Distinct()
                    .OrderBy(id => chapterRank[id]).ToList())).ToList()));
    }
}

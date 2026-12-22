using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.ScriptVersions;
using PanelForge.Application.Features.Story.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Queries.GetChapterStoryboard;

public sealed record StoryboardVersionDto(Guid Id, int Number);

public sealed record StoryboardChapterDto(
    Guid Id, decimal ChapterNumber, string? Title, ScriptStatus ScriptStatus, StoryboardVersionDto? VersionShown);

public sealed record StoryboardLineLinkDto(Guid BibleEntryId, string SurfaceText);

public sealed record StoryboardLineDto(
    Guid? ScriptLineId, int LineOrder, string Type, string? CharacterName, string Text,
    NarrationMode? NarrationMode, IReadOnlyList<StoryboardLineLinkDto> BibleLinks);

public sealed record StoryboardBibleEntryDto(
    Guid Id, string Name, BibleEntryCategory Category, BibleRevisionStatus CanonStatus, IReadOnlyList<Guid> LineIds);

public sealed record StoryboardBeatDto(
    Guid BeatId, Guid ThreadId, string ThreadTitle, PlotThreadKind ThreadKind, PlotBeatKind BeatKind,
    Guid? ScriptLineId, string? QuotedText, bool IsRetracted);

public sealed record StoryboardPanelDto(
    Guid? PanelId, int PanelNumber, int? ReadingOrder, string? Direction,
    IReadOnlyList<StoryboardLineDto> Lines, IReadOnlyList<StoryboardBibleEntryDto> BibleEntries, IReadOnlyList<StoryboardBeatDto> Beats);

public sealed record StoryboardPageDto(int PageNumber, IReadOnlyList<StoryboardPanelDto> Panels);

public sealed record StoryboardThreadDto(Guid Id, string Title, PlotThreadKind Kind, PlotThreadStatus Status);

/// <param name="UnplacedLines">Dòng chưa neo panel.</param>
/// <param name="ChapterBeats">Dấu mốc của chương không nằm trên panel nào: chưa neo dòng, hoặc neo dòng chưa vào panel.</param>
public sealed record ChapterStoryboardDto(
    StoryboardChapterDto Chapter,
    IReadOnlyList<StoryboardPageDto> Pages,
    IReadOnlyList<StoryboardLineDto> UnplacedLines,
    IReadOnlyList<StoryboardBeatDto> ChapterBeats,
    IReadOnlyList<StoryboardThreadDto> Threads);

/// <summary>
/// MIG-10: kịch bản liên kết của một chương trong một lần gọi: Trang → Panel → dòng, mục Bible gộp theo panel, dấu mốc tuyến.
/// GY-1 (spec V3 §5.7): Writer đọc bản sống (dòng đã lưu); vai khác đọc bản gửi gần nhất, chưa gửi → 409;
/// sau Gate 1 mọi vai đọc bản đã khoá. Bản gửi dựng lại từ snapshot của ScriptVersion (cùng định dạng GET script-versions/{id}).
/// </summary>
public sealed record GetChapterStoryboardQuery(Guid ChapterId, Guid UserId) : IRequest<Result<ChapterStoryboardDto>>;

public sealed class GetChapterStoryboardQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<GetChapterStoryboardQuery, Result<ChapterStoryboardDto>>
{
    public async Task<Result<ChapterStoryboardDto>> Handle(GetChapterStoryboardQuery q, CancellationToken ct)
    {
        var access = await ScriptReviewAccess.CheckAsync(db, auth, q.ChapterId, q.UserId, ScriptReviewAction.ReadSubmitted, ct);
        if (!access.IsSuccess) return Result<ChapterStoryboardDto>.Failure(access.ErrorMessage!, access.ErrorCode);
        var chapter = access.Value!.Chapter;

        Guid? versionId = chapter.ScriptStatus == ScriptStatus.Frozen
            ? chapter.FrozenScriptVersionId
            : access.Value.IsWriter ? null : chapter.LastSubmittedVersionId;
        if (versionId is null && chapter.ScriptStatus != ScriptStatus.Frozen && !access.Value.IsWriter)
            return Result<ChapterStoryboardDto>.Failure("Writer chưa gửi bản thảo đầu tiên.", ResultErrorCodes.Conflict);

        IReadOnlyList<ScriptVersionRow> rows;
        StoryboardVersionDto? shown = null;
        if (versionId is { } id)
        {
            var version = await db.ScriptVersions.AsNoTracking()
                .Where(v => v.Id == id).Select(v => new { v.VersionNumber, v.RowsJson }).FirstAsync(ct);
            rows = ScriptSnapshotBuilder.Deserialize(version.RowsJson);
            shown = new StoryboardVersionDto(id, version.VersionNumber);
        }
        else
        {
            rows = (await ScriptSnapshotBuilder.BuildAsync(db, chapter.Id, ct)).Rows;
        }

        var lineRows = rows.Where(r => r.Key.StartsWith("line:", StringComparison.Ordinal)).ToList();
        var lineIds = lineRows.Where(r => r.EntityId is not null).Select(r => r.EntityId!.Value).ToList();
        var panelIds = rows.Where(r => r.Type == "panel" && r.EntityId is not null).Select(r => r.EntityId!.Value).ToList();

        // Nhãn NarrationMode lấy theo dòng hiện tại (kể cả dòng đã xoá); snapshot không lưu trường này
        var narration = await db.ScriptLines.IgnoreQueryFilters().AsNoTracking()
            .Where(l => lineIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.NarrationMode, ct);
        var readingOrders = await db.Panels.AsNoTracking()
            .Where(p => panelIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.ReadingOrder, ct);
        var beats = await (
                from b in db.PlotThreadBeats.AsNoTracking()
                where b.ChapterId == chapter.Id && b.RetractedAt == null
                join t in db.PlotThreads on b.ThreadId equals t.Id
                orderby b.CreatedAt
                select new StoryboardBeatDto(b.Id, t.Id, t.Title, t.Kind, b.BeatKind, b.ScriptLineId, b.QuotedText, false))
            .ToListAsync(ct);
        var threads = await db.PlotThreads.AsNoTracking()
            .Where(t => t.SeriesId == chapter.SeriesId)
            .OrderBy(t => t.CreatedAt)
            .Select(t => new StoryboardThreadDto(t.Id, t.Title, t.Kind, t.Status))
            .ToListAsync(ct);

        var castEntryIds = rows.SelectMany(r => r.CastRevisions ?? []).Select(c => c.EntryId);
        var refEntryIds = lineRows.SelectMany(r => r.Refs ?? []).Select(x => x.EntryId);
        var entries = await BibleEntrySummaries.LoadAsync(db, castEntryIds.Concat(refEntryIds).ToHashSet(), ct);

        var lineOrder = 0;
        var lines = lineRows.ToDictionary(r => r, r => new StoryboardLineDto(
            r.EntityId, ++lineOrder, r.Type, r.Label, r.Text,
            r.EntityId is { } lid && narration.TryGetValue(lid, out var mode) ? mode : null,
            (r.Refs ?? []).Select(x => new StoryboardLineLinkDto(x.EntryId, x.SurfaceText)).ToList()));
        var shownLineIds = lineIds.ToHashSet();
        var placedLineIds = new HashSet<Guid>();

        StoryboardPanelDto Panel(ScriptVersionRow panel)
        {
            var panelLines = lineRows.Where(r => r.Page == panel.Page && r.Panel == panel.Panel).ToList();
            var ids = panelLines.Where(r => r.EntityId is not null).Select(r => r.EntityId!.Value).ToHashSet();
            placedLineIds.UnionWith(ids);

            var entryLines = panelLines
                .SelectMany(r => (r.Refs ?? []).Select(x => (x.EntryId, LineId: r.EntityId)))
                .Concat((panel.CastRevisions ?? []).Select(c => (c.EntryId, LineId: (Guid?)null)))
                .GroupBy(x => x.EntryId)
                .Where(g => entries.ContainsKey(g.Key))
                .Select(g =>
                {
                    var e = entries[g.Key];
                    return new StoryboardBibleEntryDto(e.Id, e.Name, e.Category, e.CanonStatus,
                        g.Where(x => x.LineId is not null).Select(x => x.LineId!.Value).Distinct().ToList());
                })
                .OrderBy(e => e.Name)
                .ToList();

            return new StoryboardPanelDto(
                panel.EntityId, panel.Panel,
                panel.EntityId is { } pid && readingOrders.TryGetValue(pid, out var order) ? order : null,
                string.IsNullOrEmpty(panel.Text) ? null : panel.Text,
                panelLines.Select(r => lines[r]).ToList(),
                entryLines,
                beats.Where(b => b.ScriptLineId is { } l && ids.Contains(l)).ToList());
        }

        var pages = rows.Where(r => r.Type == "page")
            .Select(page => new StoryboardPageDto(page.Page,
                rows.Where(r => r.Type == "panel" && r.Page == page.Page).Select(Panel).ToList()))
            .ToList();
        var unplaced = lineRows.Where(r => r.EntityId is not { } lid || !placedLineIds.Contains(lid)).Select(r => lines[r]).ToList();
        // Dấu mốc neo dòng không có trong bản đang xem thì bỏ qua
        var chapterBeats = beats
            .Where(b => b.ScriptLineId is not { } l || (shownLineIds.Contains(l) && !placedLineIds.Contains(l)))
            .ToList();

        return Result<ChapterStoryboardDto>.Success(new ChapterStoryboardDto(
            new StoryboardChapterDto(chapter.Id, chapter.ChapterNumber, chapter.Title, chapter.ScriptStatus, shown),
            pages, unplaced, chapterBeats, threads));
    }
}

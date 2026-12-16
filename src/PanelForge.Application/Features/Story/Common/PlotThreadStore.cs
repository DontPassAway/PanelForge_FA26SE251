using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Story.Models;
using PanelForge.Domain.Entities.Story;

namespace PanelForge.Application.Features.Story.Common;

internal static class PlotThreadStore
{
    public static Task<PlotThread?> FindAsync(IPanelForgeDbContext db, Guid seriesId, Guid threadId, CancellationToken ct) =>
        db.PlotThreads.Include(t => t.Beats).FirstOrDefaultAsync(t => t.Id == threadId && t.SeriesId == seriesId, ct);

    /// <summary>N3: vị trí đọc của dấu mốc (số chương hiện tại, thứ tự dòng kể cả dòng đã xoá).</summary>
    public static async Task<Func<PlotThreadBeat, ReadingPosition>> PositionsAsync(
        IPanelForgeDbContext db, IEnumerable<PlotThread> threads, CancellationToken ct)
    {
        var beats = threads.SelectMany(t => t.Beats).ToList();
        var chapterIds = beats.Select(b => b.ChapterId).Distinct().ToList();
        var lineIds = beats.Where(b => b.ScriptLineId is not null).Select(b => b.ScriptLineId!.Value).Distinct().ToList();
        var numbers = await db.Chapters.IgnoreQueryFilters().Where(c => chapterIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.ChapterNumber, ct);
        var orders = await db.ScriptLines.IgnoreQueryFilters().Where(l => lineIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => l.LineOrder, ct);
        return b => new ReadingPosition(
            numbers.GetValueOrDefault(b.ChapterId),
            b.ScriptLineId is { } id && orders.TryGetValue(id, out var order) ? order : null);
    }

    /// <summary>Chương còn hiệu lực của Series và dòng kịch bản đã lưu, chưa xoá. Lỗi: 404 chương, 400 dòng.</summary>
    public static async Task<(BeatAnchor? Anchor, string? Error, string? Code)> AnchorAsync(
        IPanelForgeDbContext db, Guid seriesId, BeatAnchorInput input, CancellationToken ct)
    {
        var chapter = await StoryAccess.FindChapterAsync(db, seriesId, input.ChapterId, ct);
        if (chapter is null) return (null, "Không tìm thấy chương.", ResultErrorCodes.NotFound);
        if (input.ScriptLineId is not { } lineId) return (new BeatAnchor(chapter, null, input.QuotedText), null, null);
        var line = await db.ScriptLines.FirstOrDefaultAsync(l => l.Id == lineId, ct);
        return line is null
            ? (null, "Dòng kịch bản chưa được lưu hoặc đã bị xoá; lưu kịch bản rồi neo lại.", ResultErrorCodes.Validation)
            : (new BeatAnchor(chapter, line, input.QuotedText), null, null);
    }

    /// <summary>Tuyến của Series (hoặc một tuyến) kèm dấu mốc và mục Bible, số truy vấn cố định.</summary>
    public static async Task<List<PlotThreadDto>> LoadDtosAsync(
        IPanelForgeDbContext db, Guid seriesId, Guid? threadId, CancellationToken ct)
    {
        var threads = await db.PlotThreads.AsNoTracking().Include(t => t.Beats)
            .Where(t => t.SeriesId == seriesId && (threadId == null || t.Id == threadId))
            .OrderBy(t => t.CreatedAt)
            .ToListAsync(ct);
        var ids = threads.Select(t => t.Id).ToList();
        var beats = threads.SelectMany(t => t.Beats).ToList();
        var chapterIds = beats.Select(b => b.ChapterId).Distinct().ToList();
        var lineIds = beats.Where(b => b.ScriptLineId is not null).Select(b => b.ScriptLineId!.Value).Distinct().ToList();

        var numbers = await db.Chapters.IgnoreQueryFilters().Where(c => chapterIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.ChapterNumber, ct);
        var lines = await db.ScriptLines.IgnoreQueryFilters().Where(l => lineIds.Contains(l.Id))
            .Select(l => new { l.Id, l.LineOrder, l.NarrationMode, l.IsDeleted })
            .ToDictionaryAsync(l => l.Id, ct);
        var entries = await (
                from link in db.PlotThreadEntryLinks
                where ids.Contains(link.ThreadId)
                join e in db.BibleEntries on link.BibleEntryId equals e.Id
                orderby e.Name
                select new { link.ThreadId, Entry = new PlotThreadEntryDto(e.Id, e.Name, e.Category) })
            .ToListAsync(ct);

        PlotBeatDto ToDto(PlotThreadBeat b)
        {
            var line = b.ScriptLineId is { } id ? lines.GetValueOrDefault(id) : null;
            return new PlotBeatDto(
                b.Id, b.BeatKind, b.ChapterId, numbers.GetValueOrDefault(b.ChapterId), b.ScriptLineId, line?.LineOrder,
                line?.NarrationMode, b.QuotedText, b.ScriptLineId is not null && (line is null || line.IsDeleted),
                !b.IsLive, b.CreatedBy, b.CreatedAt, b.RetractedAt, b.RetractedBy, b.RetractedReason);
        }

        return threads.Select(t => new PlotThreadDto(
                t.Id, t.Title, t.Kind, t.Status, t.OpenedInChapterId, t.PlannedPayoffChapter, t.ResolvedInChapterId,
                t.OwnerUserId, t.AbandonReason, t.ReopenReason, t.RowVersion,
                t.Beats.Select(ToDto)
                    .OrderBy(b => b.ChapterNumber).ThenBy(b => b.LineOrder ?? int.MaxValue).ThenBy(b => b.CreatedAt)
                    .ToList(),
                entries.Where(x => x.ThreadId == t.Id).Select(x => x.Entry).ToList()))
            .ToList();
    }

    public static async Task<PlotThreadDto> LoadDtoAsync(IPanelForgeDbContext db, PlotThread thread, CancellationToken ct) =>
        (await LoadDtosAsync(db, thread.SeriesId, thread.Id, ct)).Single();
}

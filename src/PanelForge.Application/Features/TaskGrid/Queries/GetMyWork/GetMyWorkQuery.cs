using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Features.Bible.Queries.GetBibleWorkCells;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Application.Features.TaskGrid.Queries.GetMyTaskLots;
using PanelForge.Application.Features.TaskGrid.Queries.GetTaskGridReviewQueue;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.TaskGrid.Queries.GetMyWork;

/// <summary>
/// Việc của tôi ở một Studio: lô được giao (Task Grid), hàng chờ duyệt của các Series tôi làm Editor, chương kịch bản
/// của Writer và ô việc Bible "của tôi" (plan 18 BWC-BE-MW, cùng nguồn với GET .../bible/work-cells?mine=true).
/// </summary>
public sealed record MyWorkStudioDto(
    Guid WorkspaceId, string WorkspaceName, IReadOnlyList<MyTaskLotDto> Lots,
    IReadOnlyList<TaskGridReviewItemDto> ReviewQueue, IReadOnlyList<MyScriptChapterDto>? ScriptChapters = null,
    IReadOnlyList<BibleWorkCellDto>? BibleCells = null);

public sealed record MyScriptChapterDto(
    Guid SeriesId, string SeriesTitle, Guid ChapterId, decimal ChapterNumber,
    string? ChapterTitle, DateOnly? DueDate, ScriptStatus Status);

/// <summary>
/// UIQ-11q: màn "Việc của tôi" xuyên Studio cho Writer/Artist/Letterer/Editor. Gộp lô chưa đóng (bỏ lô Completed) ở mọi
/// Studio người gọi là thành viên Active hoặc chủ sở hữu, cộng hàng chờ duyệt của các Series họ giữ vai trò Editor
/// (spec D10: vai trò theo Series). Studio không có việc nào thì không trả về.
/// </summary>
public sealed record GetMyWorkQuery(Guid UserId) : IRequest<Result<IReadOnlyList<MyWorkStudioDto>>>;

public sealed class GetMyWorkQueryHandler : IRequestHandler<GetMyWorkQuery, Result<IReadOnlyList<MyWorkStudioDto>>>
{
    private readonly IPanelForgeDbContext _db;

    public GetMyWorkQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<MyWorkStudioDto>>> Handle(GetMyWorkQuery q, CancellationToken ct)
    {
        var workspaceIds = await _db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.UserId == q.UserId && m.Status == WorkspaceMemberStatus.Active)
            .Select(m => m.WorkspaceId)
            .ToListAsync(ct);
        var studios = await _db.StudioWorkspaces.AsNoTracking()
            .Where(w => workspaceIds.Contains(w.Id) || w.OwnerId == q.UserId)
            .Select(w => new { w.Id, w.Name })
            .ToListAsync(ct);

        var editorSeries = await _db.SeriesMembers.AsNoTracking()
            .Where(sm => sm.UserId == q.UserId && !sm.IsDeleted && sm.Role == WorkspaceRole.Editor)
            .Select(sm => sm.SeriesId)
            .ToListAsync(ct);
        var studioIds = studios.Select(s => s.Id).ToList();
        var writerSeries = _db.SeriesMembers.AsNoTracking()
            .Where(m => m.UserId == q.UserId && !m.IsDeleted && m.Role == WorkspaceRole.Writer)
            .Select(m => m.SeriesId);
        var scriptChapters = await (
            from series in _db.Series.AsNoTracking()
            join chapter in _db.Chapters.AsNoTracking() on series.Id equals chapter.SeriesId
            where studioIds.Contains(series.WorkspaceId) && writerSeries.Contains(series.Id)
                && chapter.Status == ChapterStatus.PreProduction
                && !chapter.IsScriptFrozen && chapter.ScriptStatus != ScriptStatus.Frozen
            select new
            {
                series.WorkspaceId,
                Work = new MyScriptChapterDto(series.Id, series.Title, chapter.Id, chapter.ChapterNumber,
                    chapter.Title, chapter.TargetReleaseDate, chapter.ScriptStatus)
            }).ToListAsync(ct);
        var scriptByStudio = scriptChapters.ToLookup(x => x.WorkspaceId, x => x.Work);

        // Một lượt cho mọi Series mà người gọi giữ vai chuyên môn có việc Bible (số truy vấn không tăng theo số Series)
        var bibleRoleSeries = await (
            from member in _db.SeriesMembers.AsNoTracking()
            join series in _db.Series.AsNoTracking() on member.SeriesId equals series.Id
            where member.UserId == q.UserId && !member.IsDeleted && studioIds.Contains(series.WorkspaceId)
                && (member.Role == WorkspaceRole.Artist || member.Role == WorkspaceRole.Editor
                    || member.Role == WorkspaceRole.Writer)
            select series.Id).Distinct().ToListAsync(ct);
        var bibleByStudio = (await BibleWorkCellBuilder.BuildAsync(_db, bibleRoleSeries, q.UserId, ct))
            .Where(c => c.IsMine)
            .ToLookup(c => c.WorkspaceId);

        var lotsHandler = new GetMyTaskLotsQueryHandler(_db);
        var queueHandler = new GetTaskGridReviewQueueQueryHandler(_db);
        var result = new List<MyWorkStudioDto>();
        foreach (var studio in studios.OrderBy(s => s.Name))
        {
            var lots = await lotsHandler.Handle(new GetMyTaskLotsQuery(studio.Id, q.UserId, IncludeCompleted: false), ct);
            if (!lots.IsSuccess) return Result<IReadOnlyList<MyWorkStudioDto>>.Failure(lots.ErrorMessage!, lots.ErrorCode);

            var queue = new List<TaskGridReviewItemDto>();
            var studioEditorSeries = await _db.Series.AsNoTracking()
                .Where(s => s.WorkspaceId == studio.Id && editorSeries.Contains(s.Id))
                .Select(s => s.Id)
                .ToListAsync(ct);
            foreach (var seriesId in studioEditorSeries)
            {
                var items = await queueHandler.Handle(new GetTaskGridReviewQueueQuery(studio.Id, seriesId), ct);
                if (items.IsSuccess) queue.AddRange(items.Value!);
            }

            var openLots = lots.Value!.Where(l => l.Tasks.Any(t =>
                t.Status is not (StageTaskStatus.Approved or StageTaskStatus.Cancelled))).ToList();
            var scripts = scriptByStudio[studio.Id].ToList();
            var bibleCells = bibleByStudio[studio.Id].ToList();
            if (openLots.Count > 0 || queue.Count > 0 || scripts.Count > 0 || bibleCells.Count > 0)
                result.Add(new MyWorkStudioDto(studio.Id, studio.Name, openLots, queue, scripts, bibleCells));
        }

        return Result<IReadOnlyList<MyWorkStudioDto>>.Success(result);
    }
}

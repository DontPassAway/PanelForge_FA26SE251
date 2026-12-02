using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.SeriesMembers.Common;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;

namespace PanelForge.Application.Features.TaskGrid.Commands.ReopenStageTask;

/// <summary>
/// Producer mở lại ô đã duyệt (thay ReturnWork): ô về ReworkRequired, mọi ô hạ nguồn đã bắt đầu bị gắn cờ đầu vào lỗi thời
/// và phải qua Impact Review. Ô hạ nguồn chưa bắt đầu tự bị chặn Start vì tiền đề không còn Approved.
/// </summary>
/// <param name="PanelIds">Q27/REV-09: chỉ các Panel lỗi cần sửa (Panel khác giữ ảnh đã duyệt); null = cả trang.</param>
public sealed record ReopenStageTaskCommand(Guid ChapterId, Guid TaskId, Guid UserId, string Reason,
    IReadOnlyList<Guid>? PanelIds = null)
    : IRequest<Result<ReopenStageTaskResultDto>>, ITransactionalCommand;

public sealed class ReopenStageTaskCommandHandler : IRequestHandler<ReopenStageTaskCommand, Result<ReopenStageTaskResultDto>>
{
    private readonly IPanelForgeDbContext _db;

    public ReopenStageTaskCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<ReopenStageTaskResultDto>> Handle(ReopenStageTaskCommand cmd, CancellationToken ct)
    {
        static Result<ReopenStageTaskResultDto> Fail(string msg, string code = ResultErrorCodes.Validation) =>
            Result<ReopenStageTaskResultDto>.Failure(msg, code);

        if (string.IsNullOrWhiteSpace(cmd.Reason)) return Fail("Cần nêu lý do mở lại.");

        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null) return Fail($"Chapter {cmd.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);
        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked) return Fail(locked, ResultErrorCodes.Conflict);

        await _db.LockChapterAsync(chapter.Id, ct);

        var chapterTasks = await _db.StageTasks.Where(t => t.ChapterId == chapter.Id).ToListAsync(ct);
        var task = chapterTasks.FirstOrDefault(t => t.Id == cmd.TaskId);
        if (task is null) return Fail($"Ô {cmd.TaskId} không thuộc chương này.", ResultErrorCodes.NotFound);

        if (cmd.PanelIds is { Count: > 0 } panelIds)
        {
            var wanted = panelIds.Distinct().ToList();
            var onPage = await _db.Panels.AsNoTracking()
                .CountAsync(p => wanted.Contains(p.Id) && task.PageId != null && p.PageId == task.PageId, ct);
            if (onPage != wanted.Count) return Fail("Panel được chọn không thuộc trang của ô này.");
        }

        try { task.Reopen(cmd.Reason, cmd.PanelIds); }
        catch (InvalidOperationException ex) { return Fail(ex.Message, ResultErrorCodes.Conflict); }

        var stages = await TaskGridRules.LoadStagesAsync(_db, chapter.SeriesId, ct);
        var stageName = stages.FirstOrDefault(s => s.Id == task.PipelineStageId)?.Name ?? "Công đoạn trước";
        var outdated = new List<Guid>();
        foreach (var downstream in TaskGridRules.Downstream(task, stages, chapterTasks))
        {
            downstream.ClearReady(); // N4: MarkInputOutdated bỏ qua ô chưa bắt đầu
            var wasOutdated = downstream.IsInputOutdated;
            // Ô hạ nguồn cùng trang chỉ cần xem lại đúng các Panel bị mở lại; ô khác trang/cấp Chương → cả phạm vi
            downstream.MarkInputOutdated($"{stageName} được mở lại: {cmd.Reason.Trim()}",
                downstream.PageId == task.PageId ? cmd.PanelIds : null);
            if (!downstream.IsInputOutdated || wasOutdated) continue;
            downstream.UpdatedBy = cmd.UserId.ToString();
            outdated.Add(downstream.Id);
        }

        task.UpdatedBy = cmd.UserId.ToString();
        var reason = cmd.Reason.Trim();
        var assigneeByLot = await TaskGridNotifications.AssigneesByLotAsync(_db, chapterTasks.Where(t => t.Id == task.Id || outdated.Contains(t.Id)), ct);
        if (task.LotId is { } ownLot && assigneeByLot.TryGetValue(ownLot, out var owner))
            _db.Notifications.Add(TaskGridNotifications.ChangesRequested(owner, chapter.Id, stageName, $"Producer mở lại ô đã duyệt: {reason}"));
        foreach (var group in chapterTasks.Where(t => outdated.Contains(t.Id) && t.LotId is not null)
                     .GroupBy(t => assigneeByLot.GetValueOrDefault(t.LotId!.Value)).Where(g => g.Key != Guid.Empty))
            _db.Notifications.Add(TaskGridNotifications.InputOutdated(group.Key, chapter.Id, group.Count(), $"{stageName} được mở lại: {reason}"));

        if (task.ReworkRound >= 3 && _db.Notifications is not null)
        {
            var pageNumber = task.PageId.HasValue
                ? await _db.Pages.AsNoTracking().Where(p => p.Id == task.PageId.Value).Select(p => (int?)p.PageNumber).FirstOrDefaultAsync(ct)
                : null;
            var producerIds = await SeriesRoles.GetSeriesAndStudioProducerIdsAsync(_db, chapter.SeriesId, ct);
            foreach (var producerId in producerIds)
            {
                _db.Notifications.Add(TaskGridNotifications.ReworkLoopWarning(producerId, chapter.Id, chapter.ChapterNumber, stageName, task.ReworkRound, pageNumber));
            }
        }

        await TaskGridRules.RefreshLotsAsync(_db, [task.LotId], [task], ct);
        await _db.SaveChangesAsync(ct);

        var lot = task.LotId is { } lotId ? await _db.StageTaskLots.AsNoTracking().FirstOrDefaultAsync(l => l.Id == lotId, ct) : null;
        return Result<ReopenStageTaskResultDto>.Success(new((await TaskGridRules.WithSummaryAsync(_db, [StageTaskDto.From(task, lot?.AssigneeUserId, isStartable: false)], ct))[0], outdated));
    }
}

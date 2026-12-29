using System.Text.Json;
using PanelForge.Domain.Entities.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Domain.Entities.Workflow;

namespace PanelForge.Application.Features.TaskGrid.Commands.ReopenStageTask;

/// <summary>
/// Producer mở lại ô đã duyệt (thay ReturnWork): ô về ReworkRequired, mọi ô hạ nguồn đã bắt đầu bị gắn cờ đầu vào lỗi thời
/// và phải qua Impact Review. Ô hạ nguồn chưa bắt đầu tự bị chặn Start vì tiền đề không còn Approved.
/// </summary>
/// <param name="PanelIds">Q27/REV-09: chỉ các Panel lỗi cần sửa (Panel khác giữ ảnh đã duyệt); null = cả trang.</param>
/// <param name="Items">AC TASK-16.13: mục sửa có vùng khoanh trên Panel. Mỗi mục thành một ChangeRequest của ô được mở lại,
/// nên người làm thấy đúng vùng cần sửa như khi bị trả sửa. Không gửi PanelIds thì phạm vi sửa lấy theo các mục.</param>
public sealed record ReopenStageTaskCommand(Guid ChapterId, Guid TaskId, Guid UserId, string Reason,
    IReadOnlyList<Guid>? PanelIds = null, IReadOnlyList<StageTaskChangeItemRequest>? Items = null)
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
        if (chapter is null) return Fail("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);
        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked) return Fail(locked, ResultErrorCodes.Conflict);

        if (await TaskGridRules.LockEditableChapterAsync(_db, chapter.Id, ct) is { } nowLocked)
            return Fail(nowLocked, ResultErrorCodes.Conflict);

        var chapterTasks = await _db.StageTasks.Where(t => t.ChapterId == chapter.Id).ToListAsync(ct);
        var task = chapterTasks.FirstOrDefault(t => t.Id == cmd.TaskId);
        if (task is null) return Fail("Ô công việc này không thuộc chương đang mở. Tải lại trang rồi thử lại.", ResultErrorCodes.NotFound);

        var items = cmd.Items ?? [];
        foreach (var item in items)
        {
            if (item.PanelId == Guid.Empty) return Fail("Mục yêu cầu sửa bắt buộc phải chỉ định khung tranh (panelId).");
            if (string.IsNullOrWhiteSpace(item.Comment)) return Fail("Nhận xét cho từng mục không được để trống.");
            if (item.Region is { } r && (r.X is < 0 or > 1 || r.Y is < 0 or > 1 || r.W is < 0 or > 1 || r.H is < 0 or > 1))
                return Fail("Tọa độ vùng khoanh (region) phải được chuẩn hóa từ 0 đến 1.");
        }
        var scopePanelIds = cmd.PanelIds is { Count: > 0 } ? cmd.PanelIds
            : items.Count > 0 ? items.Select(i => i.PanelId).Distinct().ToList() : null;

        if (scopePanelIds is { Count: > 0 } panelIds)
        {
            var wanted = panelIds.Union(items.Select(i => i.PanelId)).Distinct().ToList();
            var onPage = await _db.Panels.AsNoTracking()
                .CountAsync(p => wanted.Contains(p.Id) && task.PageId != null && p.PageId == task.PageId, ct);
            if (onPage != wanted.Count) return Fail("Panel được chọn không thuộc trang của ô này.");
        }

        try { task.Reopen(cmd.Reason, scopePanelIds); }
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
                downstream.PageId == task.PageId ? scopePanelIds : null);
            if (!downstream.IsInputOutdated || wasOutdated) continue;
            downstream.UpdatedBy = cmd.UserId.ToString();
            outdated.Add(downstream.Id);
        }

        task.UpdatedBy = cmd.UserId.ToString();
        var reason = cmd.Reason.Trim();
        var assigneeByLot = await TaskGridNotifications.AssigneesByLotAsync(_db, chapterTasks.Where(t => t.Id == task.Id || outdated.Contains(t.Id)), ct);
        Guid? holder = task.LotId is { } ownLot && assigneeByLot.TryGetValue(ownLot, out var owner) ? owner : null;
        if (holder is { } notified)
            _db.Notifications.Add(TaskGridNotifications.ChangesRequested(notified, chapter.Id, stageName, $"Producer mở lại ô đã duyệt: {reason}"));
        if (items.Count > 0)
        {
            if (holder is not { } responsible) return Fail("Ô được mở lại chưa có người làm để nhận yêu cầu sửa.", ResultErrorCodes.Conflict);
            foreach (var item in items)
                _db.ChangeRequests.Add(ChangeRequest.CreateForStageTask(task.Id, chapter.Id, responsible, cmd.UserId, item.Comment.Trim(),
                    StageTaskChangeRegions.ToJson(item), item.PanelId, layer: item.Layer));
        }
        foreach (var group in chapterTasks.Where(t => outdated.Contains(t.Id) && t.LotId is not null)
                     .GroupBy(t => assigneeByLot.GetValueOrDefault(t.LotId!.Value)).Where(g => g.Key != Guid.Empty))
            _db.Notifications.Add(TaskGridNotifications.InputOutdated(group.Key, chapter.Id, group.Count(), $"{stageName} được mở lại: {reason}"));

        if (task.ReworkRound >= 3 && _db.Notifications is not null)
        {
            var pageNumber = task.PageId.HasValue
                ? await _db.Pages.AsNoTracking().Where(p => p.Id == task.PageId.Value).Select(p => (int?)p.PageNumber).FirstOrDefaultAsync(ct)
                : null;
            var producerIds = await SeriesCapabilities.GetSeriesAndStudioProducerIdsAsync(_db, chapter.SeriesId, ct);
            foreach (var producerId in producerIds)
            {
                _db.Notifications.Add(TaskGridNotifications.ReworkLoopWarning(producerId, chapter.Id, chapter.ChapterNumber, stageName, task.ReworkRound, pageNumber));
            }
        }

        // TASK-74.1: mở lại ô đã duyệt (gồm Pencil Editor đã duyệt) luôn để lại vết ai mở, vì sao
        _db.AuditLogs.Add(AuditLog.Create(
            action: "STAGE_TASK_REOPENED",
            entityName: nameof(StageTask),
            entityId: task.Id.ToString(),
            workspaceId: await _db.Series.AsNoTracking().Where(s => s.Id == chapter.SeriesId).Select(s => (Guid?)s.WorkspaceId).FirstOrDefaultAsync(ct),
            userId: cmd.UserId,
            changesJson: JsonSerializer.Serialize(new { ChapterId = chapter.Id, task.PageId, Stage = stageName, AssigneeUserId = holder }),
            details: reason));

        await TaskGridRules.RefreshLotsAsync(_db, [task.LotId], [task], ct);
        await _db.SaveChangesAsync(ct);

        var lot = task.LotId is { } lotId ? await _db.StageTaskLots.AsNoTracking().FirstOrDefaultAsync(l => l.Id == lotId, ct) : null;
        return Result<ReopenStageTaskResultDto>.Success(new((await TaskGridRules.WithSummaryAsync(_db, [StageTaskDto.From(task, lot?.AssigneeUserId, isStartable: false)], ct))[0], outdated));
    }
}

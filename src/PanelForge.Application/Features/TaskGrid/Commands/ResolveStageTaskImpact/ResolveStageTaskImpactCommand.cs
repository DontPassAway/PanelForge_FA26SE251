using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Workflow;

namespace PanelForge.Application.Features.TaskGrid.Commands.ResolveStageTaskImpact;

/// <summary>
/// Xử lý Impact Review cho ô mang cờ lỗi thời: Keep giữ bài, Rework đưa ô về ReworkRequired. Cần tiền đề đã duyệt lại.
/// ASG-12: Producer quyết mọi công đoạn; Editor của Series quyết ở công đoạn mình duyệt (có cổng duyệt) và Producer được báo.
/// Ghi nhật ký ai quyết.
/// </summary>
public sealed record ResolveStageTaskImpactCommand(Guid ChapterId, Guid TaskId, Guid UserId, bool Keep) : IRequest<Result<StageTaskDto>>, ITransactionalCommand;

public sealed class ResolveStageTaskImpactCommandHandler : IRequestHandler<ResolveStageTaskImpactCommand, Result<StageTaskDto>>
{
    private readonly IPanelForgeDbContext _db;

    public ResolveStageTaskImpactCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<StageTaskDto>> Handle(ResolveStageTaskImpactCommand cmd, CancellationToken ct)
    {
        static Result<StageTaskDto> Fail(string msg, string code) => Result<StageTaskDto>.Failure(msg, code);

        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null) return Fail("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);
        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked) return Fail(locked, ResultErrorCodes.Conflict);

        if (await TaskGridRules.LockEditableChapterAsync(_db, chapter.Id, ct) is { } nowLocked)
            return Fail(nowLocked, ResultErrorCodes.Conflict);

        var chapterTasks = await _db.StageTasks.Where(t => t.ChapterId == chapter.Id).ToListAsync(ct);
        var task = chapterTasks.FirstOrDefault(t => t.Id == cmd.TaskId);
        if (task is null) return Fail("Ô công việc này không thuộc chương đang mở. Tải lại trang rồi thử lại.", ResultErrorCodes.NotFound);

        var stages = await TaskGridRules.LoadStagesAsync(_db, chapter.SeriesId, ct);
        var workspaceId = await _db.Series.AsNoTracking().Where(s => s.Id == chapter.SeriesId).Select(s => s.WorkspaceId).FirstOrDefaultAsync(ct);
        var stage = stages.FirstOrDefault(s => s.Id == task.PipelineStageId);
        var byEditor = false;
        if (!await TaskGridRules.IsStudioProducerAsync(_db, workspaceId, cmd.UserId, ct))
        {
            if (stage is not { IsApprovalGate: true }
                || !await TaskGridRules.IsSeriesEditorAsync(_db, workspaceId, chapter.SeriesId, cmd.UserId, ct))
                return Fail("Chỉ Producer, hoặc Editor ở công đoạn mình duyệt, được xử lý Impact Review.", ResultErrorCodes.Forbidden);
            byEditor = true;
        }

        try { task.ResolveImpact(cmd.Keep, TaskGridRules.PrerequisitesApproved(task, stages, chapterTasks)); }
        catch (InvalidOperationException ex) { return Fail(ex.Message, ResultErrorCodes.Conflict); }

        task.UpdatedBy = cmd.UserId.ToString();
        if (!cmd.Keep && await TaskGridRules.PendingSubmissionAsync(_db, task, ct) is { } pending) pending.Supersede();
        await TaskGridRules.RefreshLotsAsync(_db, [task.LotId], [task], ct);

        // BR-14: báo người giữ ô kết quả Impact Review; giữ bài trên ô đã duyệt thì hạ nguồn có thể đến lượt
        var lot = task.LotId is { } lotId ? await _db.StageTaskLots.AsNoTracking().FirstOrDefaultAsync(l => l.Id == lotId, ct) : null;
        var stageName = stage?.Name ?? "?";
        if (lot is not null) _db.Notifications.Add(TaskGridNotifications.ImpactResolved(lot.AssigneeUserId, chapter.Id, stageName, cmd.Keep, byEditor));
        if (byEditor)
            foreach (var producerId in (await SeriesCapabilities.StudioProducerIdsAsync(_db, workspaceId, ct)).Where(id => id != cmd.UserId))
                _db.Notifications.Add(TaskGridNotifications.ImpactResolvedByEditor(producerId, chapter.Id, chapter.ChapterNumber, stageName, cmd.Keep));
        _db.AuditLogs.Add(AuditLog.Create("RESOLVE_IMPACT_REVIEW", nameof(StageTask), task.Id.ToString(), workspaceId, cmd.UserId,
            changesJson: JsonSerializer.Serialize(new { cmd.Keep, DecidedBy = cmd.UserId, ByEditor = byEditor, Stage = stageName }),
            details: "ASG-12: Impact Review decision on an outdated task grid cell."));
        if (cmd.Keep && task.Status == Domain.Enums.StageTaskStatus.Approved)
        {
            await TaskGridNotifications.AddReadyAsync(_db, [task], stages, chapterTasks, chapter.Id, ct);
            await TaskGridAutomation.AssignNextStagesAsync(_db, chapter, [task], stages, chapterTasks, ct);
        }
        await _db.SaveChangesAsync(ct);
        if (cmd.Keep) await TaskGridAutomation.NudgeChapterLockAsync(_db, chapter, ct);

        return Result<StageTaskDto>.Success((await TaskGridRules.WithSummaryAsync(_db, [StageTaskDto.From(task, lot?.AssigneeUserId, isStartable: false)], ct))[0]);
    }
}

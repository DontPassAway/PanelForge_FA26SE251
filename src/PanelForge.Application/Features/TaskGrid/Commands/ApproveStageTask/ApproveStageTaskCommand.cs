using System.Text.Json;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Workflow;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.CanvasElements.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.TaskGrid.Commands.ApproveStageTask;

/// <summary>
/// Editor/Producer duyệt một ô đã nộp (tự mở duyệt nếu ô còn Submitted). BR-06: người duyệt khác người làm ô;
/// ô đang do người khác mở duyệt thì không duyệt chồng.
/// </summary>
/// <param name="SubmissionId">Lần nộp người duyệt đang xem; đã có bản mới (Superseded) thì 409 (BR-27).</param>
public sealed record ApproveStageTaskCommand(Guid ChapterId, Guid TaskId, Guid UserId, Guid SubmissionId, bool AcceptCurrentCanvas = false)
    : IRequest<Result<StageTaskDto>>, ITransactionalCommand;

public sealed class ApproveStageTaskCommandHandler : IRequestHandler<ApproveStageTaskCommand, Result<StageTaskDto>>
{
    private readonly IPanelForgeDbContext _db;

    private readonly IPageRepository _pages;

    public ApproveStageTaskCommandHandler(IPanelForgeDbContext db, IPageRepository pages) => (_db, _pages) = (db, pages);

    public async Task<Result<StageTaskDto>> Handle(ApproveStageTaskCommand cmd, CancellationToken ct)
    {
        static Result<StageTaskDto> Fail(string msg, string code) => Result<StageTaskDto>.Failure(msg, code);

        if (cmd.SubmissionId == Guid.Empty) return Fail("Cần gửi submissionId.", ResultErrorCodes.Validation);

        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null) return Fail("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);
        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked) return Fail(locked, ResultErrorCodes.Conflict);

        if (await TaskGridRules.LockEditableChapterAsync(_db, chapter.Id, ct) is { } nowLocked)
            return Fail(nowLocked, ResultErrorCodes.Conflict);

        var chapterTasks = await _db.StageTasks.Where(t => t.ChapterId == chapter.Id).ToListAsync(ct);
        var task = chapterTasks.FirstOrDefault(t => t.Id == cmd.TaskId);
        if (task is null) return Fail("Ô công việc này không thuộc chương đang mở. Tải lại trang rồi thử lại.", ResultErrorCodes.NotFound);
        if (TaskGridRules.StaleSubmissionReason(task, cmd.SubmissionId) is { } stale) return Fail(stale, ResultErrorCodes.StaleData);

        var lot = task.LotId is { } lotId ? await _db.StageTaskLots.AsNoTracking().FirstOrDefaultAsync(l => l.Id == lotId, ct) : null;
        // BR-06: người duyệt khác cả người đang giữ lô lẫn người đã nộp bản đang chờ (ô có thể đã đổi người sau khi nộp)
        var submission = await TaskGridRules.PendingSubmissionAsync(_db, task, ct);
        if (submission is null) return Fail(TaskGridRules.StaleSubmissionMessage, ResultErrorCodes.Conflict);
        if (lot?.AssigneeUserId == cmd.UserId ||
            submission.SubmittedByUserId == cmd.UserId)
            return Fail("Bạn làm ô này nên không tự duyệt được. Nhờ người khác duyệt.", ResultErrorCodes.Forbidden);
        if (task.Status == StageTaskStatus.UnderReview && task.ReviewerUserId is { } reviewer && reviewer != cmd.UserId)
            return Fail("Ô này đang do người khác duyệt.", ResultErrorCodes.Conflict);

        var stages = await TaskGridRules.LoadStagesAsync(_db, chapter.SeriesId, ct);
        if (TaskGridRules.AwaitingSiblingBranch(task, stages, chapterTasks) is { } waiting)
            return Fail($"Chưa duyệt được: trang này còn chờ công đoạn '{waiting}' nộp.", ResultErrorCodes.Conflict);
        if (task.PageId is { } pageId && await BalloonFitRules.PendingReasonAsync(_db, pageId, ct) is { } balloon)
            return Fail(balloon, ResultErrorCodes.Conflict);
        var reviewScope = TaskGridRules.ReviewScope(task, stages, chapterTasks);
        if (await TaskGridRules.OpenChangeRequestCountAsync(_db, reviewScope, ct) is > 0 and var open)
            return Fail($"Trang còn {open} phiếu sửa chưa xử lý.", ResultErrorCodes.Conflict);
        if (await AiImageProvenanceRules.UnreviewedAiMarkReasonAsync(_db, task, stages, chapterTasks, ct) is { } aiMark)
            return Fail($"Chưa duyệt được: {aiMark}", ResultErrorCodes.Conflict);

        var changedPages = await SubmissionCanvas.ChangedPagesAsync(_db, _pages, submission, ct);
        if (changedPages.Count > 0 && !cmd.AcceptCurrentCanvas)
            return Result<StageTaskDto>.Failure(SubmissionCanvas.ChangedMessage, ResultErrorCodes.SubmissionCanvasChanged, new { changedPages });

        try
        {
            if (task.Status == StageTaskStatus.Submitted) task.OpenReview(cmd.UserId);
            task.Approve();
        }
        catch (InvalidOperationException ex) { return Fail(ex.Message, ResultErrorCodes.Conflict); }

        task.UpdatedBy = cmd.UserId.ToString();
        submission.Approve(cmd.UserId);
        if (changedPages.Count > 0)
        {
            var workspaceId = await _db.Series.Where(s => s.Id == chapter.SeriesId).Select(s => s.WorkspaceId).SingleAsync(ct);
            _db.AuditLogs.Add(AuditLog.Create("APPROVE_CURRENT_CANVAS", nameof(StageTask), task.Id.ToString(), workspaceId, cmd.UserId,
                changesJson: JsonSerializer.Serialize(new { submissionId = submission.Id, changedPages }, JsonSerializerOptions.Web)));
        }
        await TaskGridRules.VerifyResolvedChangeRequestsAsync(_db, reviewScope, cmd.UserId, ct);

        var stageName = stages.FirstOrDefault(s => s.Id == task.PipelineStageId)?.Name ?? "?";
        int? pageNum = null;
        if (task.PageId is { } pid)
        {
            var p = await _db.Pages.AsNoTracking().FirstOrDefaultAsync(page => page.Id == pid, ct);
            if (p is not null) pageNum = p.PageNumber;
        }
        if (lot is not null) _db.Notifications.Add(TaskGridNotifications.Approved(lot.AssigneeUserId, chapter.Id, stageName, pageNum));
        await TaskGridNotifications.AddReadyAsync(_db, [task], stages, chapterTasks, chapter.Id, ct);
        await TaskGridAutomation.AssignNextStagesAsync(_db, chapter, [task], stages, chapterTasks, ct);
        await TaskGridRules.RefreshLotsAsync(_db, [task.LotId], [task], ct);
        await _db.SaveChangesAsync(ct);
        await TaskGridAutomation.NudgeChapterLockAsync(_db, chapter, ct);
        return Result<StageTaskDto>.Success((await TaskGridRules.WithSummaryAsync(_db, [StageTaskDto.From(task, lot?.AssigneeUserId, isStartable: false)], ct))[0]);
    }
}

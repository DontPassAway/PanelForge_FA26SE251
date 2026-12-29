using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.TaskGrid.Commands.ConfirmChapterReview;

/// <summary>
/// Q42: người duyệt đọc lại cả chương ở tab Đọc chương rồi xác nhận duyệt cấp chương. Ô Review cấp chương xong ngay,
/// chỉ khi mọi trang đã qua duyệt Final. Quyết định 2026-12-10: Producer giao ô này cho Editor hoặc tự duyệt, nên Editor
/// của Series và Producer đều xác nhận được; ô đã giao cho ai thì chỉ người đó xác nhận.
/// </summary>
public sealed record ConfirmChapterReviewCommand(Guid ChapterId, Guid UserId)
    : IRequest<Result<StageTaskDto>>, ITransactionalCommand;

public sealed class ConfirmChapterReviewCommandHandler : IRequestHandler<ConfirmChapterReviewCommand, Result<StageTaskDto>>
{
    private readonly IPanelForgeDbContext _db;

    public ConfirmChapterReviewCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<StageTaskDto>> Handle(ConfirmChapterReviewCommand cmd, CancellationToken ct)
    {
        static Result<StageTaskDto> Fail(string msg, string code) => Result<StageTaskDto>.Failure(msg, code);

        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null) return Fail("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);
        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked) return Fail(locked, ResultErrorCodes.Conflict);

        var workspaceId = await _db.Series.AsNoTracking().Where(s => s.Id == chapter.SeriesId).Select(s => s.WorkspaceId).FirstOrDefaultAsync(ct);
        var editors = await SeriesCapabilities.UserIdsWithRoleAsync(_db, workspaceId, chapter.SeriesId, WorkspaceRole.Editor, ct);
        if (!editors.Contains(cmd.UserId)
            && !(await SeriesCapabilities.GetSeriesAndStudioProducerIdsAsync(_db, chapter.SeriesId, ct)).Contains(cmd.UserId))
            return Fail("Chỉ Editor của series hoặc Producer mới xác nhận duyệt chương.", ResultErrorCodes.Forbidden);

        if (await TaskGridRules.LockEditableChapterAsync(_db, chapter.Id, ct) is { } nowLocked)
            return Fail(nowLocked, ResultErrorCodes.Conflict);

        var stages = await TaskGridRules.LoadStagesAsync(_db, chapter.SeriesId, ct);
        var reviewStageIds = stages.Where(s => s.IsEnabled && s.AllowedRole == WorkspaceRole.Editor).Select(s => s.Id).ToHashSet();
        var chapterTasks = await _db.StageTasks.Where(t => t.ChapterId == chapter.Id).ToListAsync(ct);
        var task = chapterTasks
            .Where(t => t.PageId is null && reviewStageIds.Contains(t.PipelineStageId) && t.Status != StageTaskStatus.Cancelled)
            .OrderBy(t => stages.First(s => s.Id == t.PipelineStageId).StageOrder)
            .FirstOrDefault();
        if (task is null) return Fail("Chương này không có công đoạn duyệt cấp chương.", ResultErrorCodes.NotFound);

        var lot = task.LotId is { } lotId ? await _db.StageTaskLots.AsNoTracking().FirstOrDefaultAsync(l => l.Id == lotId, ct) : null;
        if (lot is not null && lot.AssigneeUserId != cmd.UserId)
            return Fail("Duyệt chương đã giao cho người khác.", ResultErrorCodes.Forbidden);
        if (lot is null
            && await WorkConflictValidator.EnsureCanTakeAsync(_db, chapter.SeriesId, cmd.UserId, WorkType.Review, cmd.UserId, ct, chapter.Id) is { } conflict)
            return conflict.ToFailure<StageTaskDto>();

        try { task.ConfirmChapterReview(cmd.UserId, TaskGridRules.PrerequisitesApproved(task, stages, chapterTasks)); }
        catch (InvalidOperationException ex) { return Fail(ex.Message, ResultErrorCodes.Conflict); }

        task.UpdatedBy = cmd.UserId.ToString();
        await TaskGridNotifications.AddReadyAsync(_db, [task], stages, chapterTasks, chapter.Id, ct);
        await TaskGridRules.RefreshLotsAsync(_db, [task.LotId], [task], ct);
        await _db.SaveChangesAsync(ct);
        await TaskGridAutomation.NudgeChapterLockAsync(_db, chapter, ct);
        return Result<StageTaskDto>.Success((await TaskGridRules.WithSummaryAsync(
            _db, [StageTaskDto.From(task, lot?.AssigneeUserId, isStartable: false)], ct))[0]);
    }
}

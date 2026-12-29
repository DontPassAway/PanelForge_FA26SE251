using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.TaskGrid.Commands.ClaimStageTaskReview;

/// <summary>
/// Editor mở duyệt (Open = true: Submitted → UnderReview, giữ khoá để Editor khác không duyệt đè) hoặc nhả khoá
/// (Open = false: UnderReview → Submitted, trả về hàng đợi). Nhả khoá: chính người đang duyệt hoặc Producer (gỡ khoá treo).
/// Plan 43 A6: Producer gỡ khoá của người khác phải ghi lý do (≥ 10 ký tự); người giữ khoá cũ được báo, AuditLog giữ vết.
/// </summary>
public sealed record ClaimStageTaskReviewCommand(Guid ChapterId, Guid TaskId, Guid UserId, bool Open, string? Reason = null)
    : IRequest<Result<StageTaskDto>>, ITransactionalCommand;

public sealed class ClaimStageTaskReviewCommandHandler : IRequestHandler<ClaimStageTaskReviewCommand, Result<StageTaskDto>>
{
    public const int MinReleaseReasonLength = 10;
    public const string ReleaseReasonRequiredMessage = "Ghi lý do để thu hồi khoá.";

    private readonly IPanelForgeDbContext _db;
    public ClaimStageTaskReviewCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<StageTaskDto>> Handle(ClaimStageTaskReviewCommand cmd, CancellationToken ct)
    {
        static Result<StageTaskDto> Fail(string msg, string code) => Result<StageTaskDto>.Failure(msg, code);

        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null) return Fail("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);
        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked) return Fail(locked, ResultErrorCodes.Conflict);

        if (await TaskGridRules.LockEditableChapterAsync(_db, chapter.Id, ct) is { } nowLocked)
            return Fail(nowLocked, ResultErrorCodes.Conflict);

        var task = await _db.StageTasks.FirstOrDefaultAsync(t => t.Id == cmd.TaskId && t.ChapterId == chapter.Id, ct);
        if (task is null) return Fail("Ô công việc này không thuộc chương đang mở. Tải lại trang rồi thử lại.", ResultErrorCodes.NotFound);
        var lot = task.LotId is { } lotId ? await _db.StageTaskLots.AsNoTracking().FirstOrDefaultAsync(l => l.Id == lotId, ct) : null;

        if (cmd.Open)
        {
            if (lot?.AssigneeUserId == cmd.UserId ||
                (await TaskGridRules.PendingSubmissionAsync(_db, task, ct))?.SubmittedByUserId == cmd.UserId)
                return Fail("Bạn làm ô này nên không tự duyệt được. Nhờ người khác duyệt.", ResultErrorCodes.Forbidden);
            // Plan 41: người đang giữ Vẽ/Chữ/Dịch ở Series chưa nhận duyệt được; nhận xong thì dính Duyệt (SWS-D5)
            if (await WorkConflictValidator.EnsureCanTakeAsync(_db, chapter.SeriesId, cmd.UserId, WorkType.Review, cmd.UserId, ct, chapter.Id) is { } conflict)
                return conflict.ToFailure<StageTaskDto>();
        }
        else if (task.ReviewerUserId != cmd.UserId)
        {
            var workspaceId = await _db.Series.AsNoTracking().Where(s => s.Id == chapter.SeriesId).Select(s => s.WorkspaceId).FirstAsync(ct);
            var isProducer = await _db.StudioWorkspaces.AnyAsync(w => w.Id == workspaceId && w.OwnerId == cmd.UserId, ct)
                || await _db.WorkspaceMembers.AnyAsync(m => m.WorkspaceId == workspaceId && m.UserId == cmd.UserId
                    && m.Role == WorkspaceRole.Producer && m.Status == WorkspaceMemberStatus.Active, ct);
            if (!isProducer)
                return Fail("Chỉ người đang duyệt hoặc Producer mới nhả được khoá duyệt.", ResultErrorCodes.Forbidden);
            if (task.ReviewerUserId is not null && (cmd.Reason?.Trim().Length ?? 0) < MinReleaseReasonLength)
                return Fail(ReleaseReasonRequiredMessage, ResultErrorCodes.Validation);
        }
        var oldHolder = task.ReviewerUserId;

        try
        {
            if (cmd.Open) task.OpenReview(cmd.UserId);
            else task.ReleaseReview();
        }
        catch (InvalidOperationException ex) { return Fail(ex.Message, ResultErrorCodes.Conflict); }

        task.UpdatedBy = cmd.UserId.ToString();
        if (!cmd.Open && oldHolder is { } holder && holder != cmd.UserId)
            await RecordReleaseAsync(chapter.SeriesId, chapter.Id, task, holder, cmd.UserId, cmd.Reason!.Trim(), ct);
        await _db.SaveChangesAsync(ct);
        return Result<StageTaskDto>.Success((await TaskGridRules.WithSummaryAsync(_db, [StageTaskDto.From(task, lot?.AssigneeUserId, isStartable: false)], ct))[0]);
    }

    private async Task RecordReleaseAsync(Guid seriesId, Guid chapterId, StageTask task, Guid holder, Guid actorId, string reason, CancellationToken ct)
    {
        var actorName = await _db.Users.AsNoTracking().Where(u => u.Id == actorId).Select(u => u.FullName).FirstOrDefaultAsync(ct) ?? "Producer";
        var page = task.PageId is { } pageId
            ? await _db.Pages.AsNoTracking().Where(p => p.Id == pageId).Select(p => (int?)p.PageNumber).FirstOrDefaultAsync(ct)
            : null;
        _db.Notifications.Add(Notification.Create(holder, NotificationType.AssignmentUnassigned,
            $"{actorName} thu hồi khoá trang {page?.ToString() ?? "-"}: {reason}", reason, chapterId: chapterId));
        _db.AuditLogs.Add(AuditLog.Create(
            action: "REVIEW_LOCK_RELEASED",
            entityName: nameof(StageTask),
            entityId: task.Id.ToString(),
            workspaceId: await _db.Series.AsNoTracking().Where(s => s.Id == seriesId).Select(s => (Guid?)s.WorkspaceId).FirstOrDefaultAsync(ct),
            userId: actorId,
            changesJson: JsonSerializer.Serialize(new { ChapterId = chapterId, task.PageId, ReviewerUserId = holder }),
            details: reason));
    }
}

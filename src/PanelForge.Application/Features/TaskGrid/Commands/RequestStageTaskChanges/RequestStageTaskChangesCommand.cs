using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.Assignments.Models;
using PanelForge.Application.Features.CanvasElements.Common;
using PanelForge.Application.Features.MemberWork.Common;
using PanelForge.Application.Features.SeriesMembers.Common;
using PanelForge.Application.Features.TaskGrid.Commands.AssignStageTaskLots;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Services;

namespace PanelForge.Application.Features.TaskGrid.Commands.RequestStageTaskChanges;

/// <summary>
/// Editor/Producer trả ô đã nộp về ReworkRequired kèm nhận xét bắt buộc (BR-06: khác người làm; ô đang do người khác duyệt thì không chồng).
/// Q35 / BR-39: <see cref="Items"/> là các mục yêu cầu sửa theo từng Panel. Mỗi mục sinh đúng một ChangeRequest cho Panel đó,
/// gửi tới ô đúng lớp lỗi của trang: lớp Artwork → ô vẽ, lớp Lettering → ô làm chữ. Ô nhận đang chờ duyệt (hoặc đã tự duyệt)
/// cũng bị trả về. Lỗi lớp Artwork trên khung có bóng thoại bật cờ Check Balloon Fit (REV-03).
/// </summary>
/// <param name="PanelIds">Panel cần sửa (góp ý ghim trên Panel); null = cả trang.</param>
/// <param name="ReassignToUserId">UHC-08: người nộp đã rời, giao ô bị trả cho người này trong cùng transaction.</param>
/// <param name="LeaveForProducer">UHC-08: người nộp đã rời, để ô ở hàng chưa giao kèm phiếu sửa cho Producer. Mặc định khi không chọn gì.</param>
public sealed record RequestStageTaskChangesCommand(
    Guid ChapterId,
    Guid TaskId,
    Guid UserId,
    IReadOnlyList<StageTaskChangeItemRequest>? Items = null,
    string? Comment = null,
    IReadOnlyList<ChangeRequestItemRequest>? Changes = null,
    IReadOnlyList<Guid>? PanelIds = null,
    DateTime? ReworkDueDate = null,
    Guid? ReassignToUserId = null,
    bool LeaveForProducer = false)
    : IRequest<Result<StageTaskDto>>, ITransactionalCommand
{
    public RequestStageTaskChangesCommand(Guid chapterId, Guid taskId, Guid userId, string comment)
        : this(chapterId, taskId, userId, null, comment, null, null) { }

    public RequestStageTaskChangesCommand(Guid chapterId, Guid taskId, Guid userId, string comment, IReadOnlyList<ChangeRequestItemRequest>? changes)
        : this(chapterId, taskId, userId, null, comment, changes, null) { }

    public RequestStageTaskChangesCommand(Guid chapterId, Guid taskId, Guid userId, string comment, IReadOnlyList<Guid>? PanelIds = null)
        : this(chapterId, taskId, userId, null, comment, null, PanelIds) { }
}

public sealed class RequestStageTaskChangesCommandHandler : IRequestHandler<RequestStageTaskChangesCommand, Result<StageTaskDto>>
{
    /// <summary>ASG-12: màn duyệt không gửi hạn sửa thì yêu cầu sửa vẫn có hạn, bằng hạn gợi ý +2 ngày.</summary>
    public const int DefaultReworkDays = 2;
    private const string ClaimedByOtherMessage = "Ô này đang do người khác duyệt.";

    private readonly IPanelForgeDbContext _db;
    private readonly IPageRepository _pages;

    public RequestStageTaskChangesCommandHandler(IPanelForgeDbContext db, IPageRepository pages)
    {
        _db = db;
        _pages = pages;
    }

    public async Task<Result<StageTaskDto>> Handle(RequestStageTaskChangesCommand cmd, CancellationToken ct)
    {
        static Result<StageTaskDto> Fail(string msg, string code) => Result<StageTaskDto>.Failure(msg, code);

        // Chuẩn hoá items từ cmd.Items (hoặc chuyển đổi từ cmd.Changes/cmd.PanelIds nếu có)
        var items = cmd.Items?.ToList();
        if ((items is null || items.Count == 0) && cmd.Changes is { Count: > 0 } legacyChanges)
        {
            items = legacyChanges.Select(c => new StageTaskChangeItemRequest(
                c.PanelId ?? Guid.Empty,
                c.Layer,
                c.Description,
                null,
                c.RegionJson)).ToList();
        }
        else if ((items is null || items.Count == 0) && cmd.PanelIds is { Count: > 0 } pids)
        {
            if (string.IsNullOrWhiteSpace(cmd.Comment))
                return Fail("Trả về phải kèm nhận xét.", ResultErrorCodes.Validation);

            items = pids.Select(pid => new StageTaskChangeItemRequest(
                pid,
                ChangeRequestLayer.Artwork,
                cmd.Comment.Trim(),
                null,
                null)).ToList();
        }

        if (items is null || items.Count == 0)
            return Fail("Danh sách mục yêu cầu sửa không được để trống.", ResultErrorCodes.Validation);

        foreach (var item in items)
        {
            if (item.PanelId == Guid.Empty)
                return Fail("Mục yêu cầu sửa bắt buộc phải chỉ định khung tranh (panelId).", ResultErrorCodes.Validation);
            if (item.Layer is not (ChangeRequestLayer.Artwork or ChangeRequestLayer.Lettering))
                return Fail("Lớp lỗi bắt buộc phải là Artwork hoặc Lettering.", ResultErrorCodes.Validation);
            if (string.IsNullOrWhiteSpace(item.Comment))
                return Fail("Nhận xét cho từng mục không được để trống.", ResultErrorCodes.Validation);
            if (!Enum.IsDefined(item.Reason))
                return Fail("Lý do của mục yêu cầu sửa không hợp lệ.", ResultErrorCodes.Validation);
            if (item.Region is { } r)
            {
                if (r.X < 0 || r.X > 1 || r.Y < 0 || r.Y > 1 || r.W < 0 || r.W > 1 || r.H < 0 || r.H > 1)
                    return Fail("Tọa độ vùng khoanh (region) phải được chuẩn hóa từ 0 đến 1.", ResultErrorCodes.Validation);
            }
        }

        var comment = !string.IsNullOrWhiteSpace(cmd.Comment)
            ? cmd.Comment.Trim()
            : string.Join("; ", items.Select(i => i.Comment.Trim()));
        if (string.IsNullOrWhiteSpace(comment))
            return Fail("Trả về phải kèm nhận xét.", ResultErrorCodes.Validation);

        // ASG-12: hạn sửa phải ở tương lai (cho phép lệch giờ máy vài phút)
        if (cmd.ReworkDueDate is { } reworkDue && reworkDue < DateTime.UtcNow.AddMinutes(-5))
            return Fail("Hạn sửa phải sau thời điểm hiện tại.", ResultErrorCodes.Validation);
        var reworkDueDate = cmd.ReworkDueDate ?? DateTime.UtcNow.AddDays(DefaultReworkDays);

        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null) return Fail("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);
        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked) return Fail(locked, ResultErrorCodes.Conflict);

        if (await TaskGridRules.LockEditableChapterAsync(_db, chapter.Id, ct) is { } nowLocked)
            return Fail(nowLocked, ResultErrorCodes.Conflict);

        var chapterTasks = await _db.StageTasks.Where(t => t.ChapterId == chapter.Id).ToListAsync(ct);
        var task = chapterTasks.FirstOrDefault(t => t.Id == cmd.TaskId);
        if (task is null) return Fail("Ô công việc này không thuộc chương đang mở. Tải lại trang rồi thử lại.", ResultErrorCodes.NotFound);
        if (task.PageId is null)
            return Fail("Yêu cầu sửa theo khung chỉ dùng cho ô cấp trang.", ResultErrorCodes.Validation);

        var pageId = task.PageId.Value;
        var pagePanels = await _db.Panels.AsNoTracking().Where(p => p.PageId == pageId).Select(p => p.Id).ToListAsync(ct);
        var validPanelIds = pagePanels.ToHashSet();
        foreach (var item in items)
        {
            if (!validPanelIds.Contains(item.PanelId))
                return Fail("Có khung tranh không thuộc trang của ô công việc này.", ResultErrorCodes.Validation);
        }

        var lots = await _db.StageTaskLots.AsNoTracking().Where(l => l.ChapterId == chapter.Id)
            .ToDictionaryAsync(l => l.Id, l => l.AssigneeUserId, ct);
        Guid? HolderOf(StageTask t) => t.LotId is { } id && lots.TryGetValue(id, out var u) ? u : null;

        var stages = await TaskGridRules.LoadStagesAsync(_db, chapter.SeriesId, ct);
        var stageById = stages.ToDictionary(s => s.Id);
        var returned = new List<StageTask>();

        // TASK-425.36 (KE_HOACH mục 17): "lệch bước trước" chỉ cho bản Lên nét / Tô phẳng có AI của panel đó trong bài đang chờ duyệt
        var deviated = items.Where(i => i.Reason == ChangeRequestReason.AiDeviatesFromPreviousStage).ToList();
        if (deviated.Count > 0)
        {
            if (deviated.Any(i => i.Layer != ChangeRequestLayer.Artwork)
                || stageById.GetValueOrDefault(task.PipelineStageId)?.AiImageTool is not (AiImageTool.LineArt or AiImageTool.FlatColor))
                return Fail("Lý do \"lệch bước trước\" chỉ dùng khi trả bản Lên nét / Tô phẳng (lớp tranh).", ResultErrorCodes.Validation);
            var pending = await TaskGridRules.PendingSubmissionAsync(_db, task, ct);
            var refIds = pending?.ArtworkReferenceIds ?? [];
            var aiPanels = (await _db.AssetReferences.AsNoTracking().Where(r => refIds.Contains(r.Id)).ToListAsync(ct))
                .Where(r => r.HasAiLineage).Select(r => r.PanelId).ToHashSet();
            if (!aiPanels.Contains(null) && deviated.FirstOrDefault(i => !aiPanels.Contains(i.PanelId)) is { } notAi)
                return Fail("Có khung tranh không dùng ảnh AI; lý do \"lệch bước trước\" chỉ dùng cho bản có AI.",
                    ResultErrorCodes.Validation);
        }

        // UHC-P2/UHC-08: phiếu sửa không gắn cho người đã rời. Ô nhận mà người giữ đã rời thì giao người khác hoặc để Producer giao.
        var workspaceId = await _db.Series.AsNoTracking().Where(s => s.Id == chapter.SeriesId).Select(s => s.WorkspaceId).FirstOrDefaultAsync(ct);
        var activeUsers = await SeriesRoles.ActiveUserIdsAsync(_db, workspaceId, chapter.SeriesId, ct);
        bool HolderLeft(StageTask t) => HolderOf(t) is { } h && !activeUsers.Contains(h);
        var departed = items.Select(i => TargetFor(i.Layer) ?? task).Distinct()
            .Where(t => HolderLeft(t) || (HolderOf(t) is null && HolderLeft(task)))
            .ToDictionary(t => t, t => (LotId: t.LotId, Holder: HolderOf(t) ?? HolderOf(task)!.Value));
        if (cmd.ReassignToUserId is not null && cmd.LeaveForProducer)
            return Fail("Chỉ chọn một: giao người khác sửa, hoặc để Producer giao.", ResultErrorCodes.Validation);
        if (departed.Count == 0 && (cmd.ReassignToUserId is not null || cmd.LeaveForProducer))
            return Fail("Người nộp vẫn đang trong đội ngũ, không cần chọn người sửa khác.", ResultErrorCodes.Conflict);
        if (departed.Count > 0 && cmd.ReassignToUserId is { } receiver)
        {
            if (receiver == cmd.UserId) return Fail("Không thể giao ô sửa cho chính người duyệt. Hãy chọn thành viên khác.", ResultErrorCodes.Forbidden);
            if (!activeUsers.Contains(receiver))
                return Fail("Người nhận không phải thành viên đang hoạt động của Series.", ResultErrorCodes.Conflict);
            var check = await AssignDepartedAsync(receiver, dryRun: true);
            if (!check.IsSuccess) return Fail(check.ErrorMessage!, check.ErrorCode ?? ResultErrorCodes.Validation);
        }

        // Trả về theo lớp (Kiên chốt 04/12): chỉ ô chịu lớp lỗi phải nộp lại. Ô đang duyệt chỉ bị trả khi có mục thuộc lớp của nó;
        // không thì giữ bài nộp, chờ nhánh kia nộp lại (AwaitingSiblingBranch chặn duyệt tới lúc đó).
        if (items.Any(i => (TargetFor(i.Layer) ?? task) == task))
        {
            if (await ReturnAsync(task) is { } error) return error;
        }
        else
        {
            if (task.Status is not (StageTaskStatus.Submitted or StageTaskStatus.UnderReview))
                return Fail("Ô này không ở trạng thái chờ duyệt.", ResultErrorCodes.Conflict);
            if (HolderOf(task) == cmd.UserId)
                return Fail("Bạn làm ô này nên không tự duyệt được. Nhờ người khác duyệt.", ResultErrorCodes.Forbidden);
            if (ClaimedByOther(task)) return Fail(ClaimedByOtherMessage, ResultErrorCodes.Conflict);
        }

        // ── Q35 / BR-39: Mỗi mục sinh đúng 1 ChangeRequest cho panelId đó ──
        foreach (var item in items)
        {
            var target = TargetFor(item.Layer) ?? task;
            if (target != task && await ReturnAsync(target) is { } targetError) return targetError;
            var responsible = departed.ContainsKey(target)
                ? cmd.ReassignToUserId ?? Guid.Empty // Guid.Empty: chưa có người nhận, theo ô sang người Producer giao sau
                : HolderOf(target) ?? HolderOf(task);
            if (responsible is null) return Fail("Ô nhận yêu cầu sửa chưa có người làm.", ResultErrorCodes.Conflict);

            var regionJson = StageTaskChangeRegions.ToJson(item);

            var changeRequest = ChangeRequest.CreateForStageTask(
                target.Id,
                chapter.Id,
                responsible.Value,
                cmd.UserId,
                item.Comment.Trim(),
                regionJson,
                item.PanelId,
                null,
                item.Layer,
                null,
                reworkDueDate);
            changeRequest.SetReason(item.Reason);
            _db.ChangeRequests?.Add(changeRequest);

            if (item.Layer == ChangeRequestLayer.Artwork)
                await BalloonFitRules.FlagAsync(_db, _pages, pageId, item.PanelId, ct);
        }

        // BR-40: Cảnh báo mềm cho Producer từ vòng trả sửa thứ 3 trở đi
        if (_db.Notifications is not null)
        {
            var highReworkTasks = returned.Where(t => t.ReworkRound >= 3).ToList();
            if (highReworkTasks.Count > 0)
            {
                var pageNumber = await _db.Pages.AsNoTracking()
                    .Where(p => p.Id == pageId)
                    .Select(p => (int?)p.PageNumber)
                    .FirstOrDefaultAsync(ct);
                var producerIds = await SeriesRoles.GetSeriesAndStudioProducerIdsAsync(_db, chapter.SeriesId, ct);
                foreach (var rTask in highReworkTasks)
                {
                    var stName = stageById.GetValueOrDefault(rTask.PipelineStageId)?.Name ?? "Công đoạn";
                    foreach (var producerId in producerIds)
                    {
                        _db.Notifications.Add(TaskGridNotifications.ReworkLoopWarning(
                            producerId, chapter.Id, chapter.ChapterNumber, stName, rTask.ReworkRound, pageNumber));
                    }
                }
            }
        }

        if (departed.Count > 0) await DetachDepartedAsync();
        await TaskGridRules.RefreshLotsAsync(_db, returned.Select(c => c.LotId).Concat(departed.Values.Select(d => d.LotId)),
            returned.Union(departed.Keys).ToList(), ct);
        await _db.SaveChangesAsync(ct);
        if (departed.Count > 0 && cmd.ReassignToUserId is { } newHolder)
        {
            var assigned = await AssignDepartedAsync(newHolder, dryRun: false);
            // Đã lưu phần trả về nên phải ném để TransactionBehavior rollback; bước dryRun ở trên đã loại các lỗi thường gặp
            if (!assigned.IsSuccess) throw new InvalidOperationException(assigned.ErrorMessage);
        }
        return Result<StageTaskDto>.Success((await TaskGridRules.WithSummaryAsync(
            _db, [StageTaskDto.From(task, departed.ContainsKey(task) ? cmd.ReassignToUserId : HolderOf(task), isStartable: false)], ct))[0]);

        // Trả một ô về ReworkRequired (ô đang chờ duyệt, hoặc ô cuối nhánh kia đã tự duyệt); ô chưa nộp chỉ nhận phiếu sửa
        async Task<Result<StageTaskDto>?> ReturnAsync(StageTask cell)
        {
            var isMain = cell == task;
            if (!isMain && cell.Status == StageTaskStatus.Approved)
            {
                // Cuối nhánh song song chỉ ghép vào chính ô đang bị trả, nên không có ô hạ nguồn đã bắt đầu cần gắn cờ
                if (HolderOf(cell) == cmd.UserId) return Fail("Bạn làm ô này nên không tự duyệt được. Nhờ người khác duyệt.", ResultErrorCodes.Forbidden);
                try { cell.Reopen(comment); }
                catch (InvalidOperationException ex) { return Fail(ex.Message, ResultErrorCodes.Conflict); }
                Notify(cell);
                return null;
            }
            if (!isMain && cell.Status is not (StageTaskStatus.Submitted or StageTaskStatus.UnderReview)) return null;

            // BR-06: người duyệt khác cả người đang giữ lô lẫn người đã nộp bản đang chờ (ô có thể đã đổi người sau khi nộp)
            var submission = await TaskGridRules.PendingSubmissionAsync(_db, cell, ct);
            if (HolderOf(cell) == cmd.UserId || submission?.SubmittedByUserId == cmd.UserId)
                return Fail("Bạn làm ô này nên không tự duyệt được. Nhờ người khác duyệt.", ResultErrorCodes.Forbidden);
            if (ClaimedByOther(cell)) return Fail(ClaimedByOtherMessage, ResultErrorCodes.Conflict);
            try
            {
                if (cell.Status == StageTaskStatus.Submitted) cell.OpenReview(cmd.UserId);
                cell.RequestChanges(TaskGridRules.PrerequisitesApproved(cell, stages, chapterTasks), isMain ? (cmd.PanelIds ?? items?.Select(i => i.PanelId).Distinct().ToList()) : null);
            }
            catch (InvalidOperationException ex) { return Fail(ex.Message, ResultErrorCodes.Conflict); }

            submission?.Reject(cmd.UserId, comment);
            Notify(cell);
            return null;
        }

        bool ClaimedByOther(StageTask cell) =>
            cell.Status == StageTaskStatus.UnderReview && cell.ReviewerUserId is { } reviewer && reviewer != cmd.UserId;

        void Notify(StageTask cell)
        {
            returned.Add(cell);
            cell.UpdatedBy = cmd.UserId.ToString();
            if ((departed.ContainsKey(cell) ? cmd.ReassignToUserId : HolderOf(cell)) is { } holder && activeUsers.Contains(holder))
                _db.Notifications.Add(TaskGridNotifications.ChangesRequested(holder, chapter.Id,
                    stageById.GetValueOrDefault(cell.PipelineStageId)?.Name ?? "?", comment));
        }

        StageTask? TargetFor(ChangeRequestLayer layer) => TargetOf(task, layer, stages, chapterTasks);

        Task<Result<AssignStageTaskLotsResultDto>> AssignDepartedAsync(Guid userId, bool dryRun) =>
            new AssignStageTaskLotsCommandHandler(_db).Handle(new AssignStageTaskLotsCommand(chapter.Id, cmd.UserId,
                departed.Keys.GroupBy(t => t.PipelineStageId)
                    .Select(g => new StageTaskLotRequest(g.Key, userId, g.Select(t => t.Id).ToList(), DueDate: reworkDueDate)).ToList(),
                dryRun), ct);

        // Ô của người đã rời không còn người giữ: lô cũ bỏ ô này, rồi giao như ô chưa giao (ngay bây giờ hoặc khi Producer chọn)
        async Task DetachDepartedAsync()
        {
            foreach (var cell in departed.Keys.Where(c => c.LotId is not null))
            {
                if (cell.Status == StageTaskStatus.ReworkRequired) cell.DetachHolder();
                else cell.Unassign();
            }
            foreach (var holder in departed.GroupBy(d => d.Value.Holder))
                MemberWorkRelease.AuditReleased(_db, workspaceId, holder.Key, cmd.UserId,
                    new ReleasedWork(holder.Select(d => d.Key.Id).ToList(), Reassigned: cmd.ReassignToUserId is null ? 0 : holder.Count()));
            if (cmd.ReassignToUserId is not null) return;

            var pageNumber = await _db.Pages.AsNoTracking().Where(p => p.Id == pageId).Select(p => (int?)p.PageNumber).FirstOrDefaultAsync(ct);
            foreach (var producerId in await MemberWorkRelease.CoordinatorsAsync(_db, workspaceId, null, ct))
                foreach (var cell in departed.Keys)
                    _db.Notifications.Add(TaskGridNotifications.ReworkNeedsAssignee(producerId, chapter.Id, chapter.ChapterNumber,
                        stageById.GetValueOrDefault(cell.PipelineStageId)?.Name ?? "?", pageNumber));
        }
    }

    /// <summary>Ô cùng trang chịu lớp lỗi: chính ô bị trả nếu đúng lớp, không thì bước cuối nhánh song song thuộc lớp đó (Gate 2 ghép).</summary>
    internal static StageTask? TargetOf(
        StageTask task, ChangeRequestLayer layer, IReadOnlyList<PipelineStage> stages, IReadOnlyList<StageTask> chapterTasks)
    {
        if (stages.FirstOrDefault(s => s.Id == task.PipelineStageId) is not { } stage) return null;
        if (IsLettering(stage) == (layer == ChangeRequestLayer.Lettering)) return task;
        var sibling = StageDependencies.SiblingBranchEnds(stage, TaskGridRules.StagesForPage(task.PageId, stages, chapterTasks))
            .FirstOrDefault(s => IsLettering(s) == (layer == ChangeRequestLayer.Lettering));
        return sibling is null
            ? null
            : chapterTasks.FirstOrDefault(t => t.PipelineStageId == sibling.Id && t.PageId == task.PageId &&
                                               t.Status != StageTaskStatus.Cancelled);
    }

    private static bool IsLettering(PipelineStage s) =>
        s.AllowedRole == WorkspaceRole.Letterer || s.Slug is "letter" or "lettering";
}

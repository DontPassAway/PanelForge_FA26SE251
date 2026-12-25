using System.Text.Json;
using MediatR;
using PanelForge.Application.Features.SeriesMembers.Common;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.TaskGrid.Commands.AssignStageTaskLots;

/// <summary>
/// Producer giao nhiều lô trong một lần, tất cả hoặc không: mỗi lô = một người + các ô Unassigned cùng công đoạn.
/// Người nhận phải là thành viên Active của Workspace, đúng vai trò của công đoạn. <c>DryRun</c> chỉ kiểm tra và trả kết quả
/// từng ô (đổi ngay / cần xác nhận / khoá kèm lý do).
/// ASG-11 bàn giao (<c>Reassign</c>): Producer đổi người mọi ô; Editor của Series đổi người ô thuộc công đoạn có cổng duyệt
/// (công đoạn Editor duyệt) và Producer được báo. Ô đang làm dở cần xác nhận, lý do (Other kèm ghi chú) và chế độ tiếp nhận.
/// Người cũ mất quyền ghi ngay vì quyền ghi theo người giữ lô (WorkScopeGuard).
/// </summary>
public sealed record AssignStageTaskLotsCommand(
    Guid ChapterId, Guid UserId, IReadOnlyList<StageTaskLotRequest> Lots, bool DryRun, bool Reassign = false,
    bool ConfirmStartedWork = false, IReadOnlyDictionary<Guid, uint>? ExpectedRowVersions = null,
    HandoverReason? Reason = null, string? Note = null, HandoverTakeover Takeover = HandoverTakeover.Continue)
    : IRequest<Result<AssignStageTaskLotsResultDto>>, ITransactionalCommand;

public sealed class AssignStageTaskLotsCommandHandler : IRequestHandler<AssignStageTaskLotsCommand, Result<AssignStageTaskLotsResultDto>>
{
    private readonly IPanelForgeDbContext _db;

    public const int MaxNoteLength = 500;

    public AssignStageTaskLotsCommandHandler(IPanelForgeDbContext db) => _db = db;

    private static bool IsStarted(StageTask t) =>
        t.LotId is not null && (t.Status is StageTaskStatus.InProgress or StageTaskStatus.ReworkRequired);

    /// <summary>ASG-11: ô nào đổi người được, ô nào cần xác nhận, ô nào khoá (và vì sao).</summary>
    private static StageTaskCheckDto Check(StageTask t, bool reassign) => t switch
    {
        { Status: StageTaskStatus.Cancelled } => new(t.Id, StageTaskCheckOutcome.Locked, "Ô đã huỷ."),
        _ when !reassign => t.AwaitsAssignee
            ? new(t.Id, StageTaskCheckOutcome.Change)
            : new(t.Id, StageTaskCheckOutcome.Locked, "Ô đã có người; dùng đổi người."),
        { IsInputOutdated: true } => new(t.Id, StageTaskCheckOutcome.Locked, "Đầu vào lỗi thời: xử lý Impact Review trước khi đổi người."),
        { Status: StageTaskStatus.Submitted or StageTaskStatus.UnderReview } =>
            new(t.Id, StageTaskCheckOutcome.Locked, "Đã nộp, đang chờ duyệt: không đổi người."),
        { Status: StageTaskStatus.Approved } => new(t.Id, StageTaskCheckOutcome.Locked, "Đã duyệt: mở lại ô trước khi đổi người."),
        _ when IsStarted(t) => new(t.Id, StageTaskCheckOutcome.NeedsConfirmation, "Đang làm dở: cần xác nhận và lý do chuyển."),
        _ => new(t.Id, StageTaskCheckOutcome.Change),
    };

    public async Task<Result<AssignStageTaskLotsResultDto>> Handle(AssignStageTaskLotsCommand cmd, CancellationToken ct)
    {
        static Result<AssignStageTaskLotsResultDto> Fail(string msg, string code = ResultErrorCodes.Validation) =>
            Result<AssignStageTaskLotsResultDto>.Failure(msg, code);

        if (cmd.Lots.Count == 0) return Fail("Cần ít nhất một lô.");
        if (cmd.Lots.Any(l => l.TaskIds.Count == 0)) return Fail("Không tạo lô rỗng: mỗi lô cần ít nhất một ô.");
        var allTaskIds = cmd.Lots.SelectMany(l => l.TaskIds).ToList();
        if (allTaskIds.Distinct().Count() != allTaskIds.Count) return Fail("Một ô không được nằm trong hai lô.");

        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null) return Fail($"Chapter {cmd.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);
        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked) return Fail(locked, ResultErrorCodes.Conflict);
        if (AssignmentRules.ProductionNotStartedReason(chapter) is { } notStarted) return Fail(notStarted, ResultErrorCodes.Conflict);

        if (!cmd.DryRun && await TaskGridRules.LockEditableChapterAsync(_db, chapter.Id, ct) is { } nowLocked)
            return Fail(nowLocked, ResultErrorCodes.Conflict);

        var workspaceId = await _db.Series.AsNoTracking()
            .Where(s => s.Id == chapter.SeriesId).Select(s => s.WorkspaceId).FirstOrDefaultAsync(ct);
        // N4: cần mọi ô của chương để biết tiền đề đã duyệt chưa (ghi ReadyAt khi giao)
        var chapterTasks = await _db.StageTasks.Where(t => t.ChapterId == chapter.Id).ToListAsync(ct);
        var tasks = chapterTasks.Where(t => allTaskIds.Contains(t.Id)).ToList();
        if (tasks.Count != allTaskIds.Count) return Fail("Có ô không thuộc chương này.", ResultErrorCodes.NotFound);

        var stageIds = cmd.Lots.Select(l => l.PipelineStageId).Distinct().ToList();
        var stages = await _db.PipelineStages.AsNoTracking().Where(s => stageIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        var oldLotIds = tasks.Select(t => t.LotId).Where(id => id != null).Distinct().ToList();
        var oldLots = oldLotIds.Count > 0
            ? await _db.StageTaskLots.AsNoTracking().Where(l => oldLotIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct)
            : [];
        var requestedHolder = cmd.Lots.SelectMany(l => l.TaskIds.Select(id => (id, l.AssigneeUserId))).ToDictionary(x => x.id, x => x.AssigneeUserId);
        // Ô đang làm giữ nguyên người (chỉ đổi hạn/ghi chú lô) không phải bàn giao: không cần xác nhận hay lý do.
        bool KeepsHolder(StageTask t) =>
            t.LotId is { } l && oldLots.TryGetValue(l, out var old) && old.AssigneeUserId == requestedHolder[t.Id];
        bool IsHandedOver(StageTask t) => IsStarted(t) && !KeepsHolder(t);
        var checks = tasks.Select(t => IsStarted(t) && KeepsHolder(t) && !t.IsInputOutdated
            ? new StageTaskCheckDto(t.Id, StageTaskCheckOutcome.Change, null)
            : Check(t, cmd.Reassign)).ToList();
        var note = cmd.Note?.Trim() is { Length: > 0 } n ? n : null;
        var byEditor = false;

        if (cmd.Reassign)
        {
            if (!await TaskGridRules.IsStudioProducerAsync(_db, workspaceId, cmd.UserId, ct))
            {
                // ASG-11: Editor của Series đổi người ở công đoạn mình duyệt (có cổng duyệt); công đoạn khác thuộc Producer.
                if (!await TaskGridRules.IsSeriesEditorAsync(_db, workspaceId, chapter.SeriesId, cmd.UserId, ct)
                    || stages.Values.Any(s => !s.IsApprovalGate))
                    return Fail("Chỉ Producer, hoặc Editor ở công đoạn mình duyệt, được đổi người cho ô đã giao.", ResultErrorCodes.Forbidden);
                byEditor = true;
            }

            if (!cmd.DryRun)
            {
                var started = tasks.Where(IsHandedOver).ToList();
                if (started.Count > 0 && !cmd.ConfirmStartedWork)
                    return Fail($"{started.Count} ô đang có người làm dở. Cần xác nhận đổi người; người đang làm sẽ bị gỡ khỏi các ô này.",
                        ResultErrorCodes.Conflict);
                if (started.FirstOrDefault(t => cmd.ExpectedRowVersions is null
                        || !cmd.ExpectedRowVersions.TryGetValue(t.Id, out var seen) || seen != t.RowVersion) is { } changed)
                    return Fail($"Ô {changed.Id} vừa thay đổi hoặc thiếu phiên bản. Tải lại lưới rồi thử lại.", ResultErrorCodes.Conflict);
                if (started.Count > 0 && cmd.Reason is null)
                    return Fail("Chuyển ô đang làm dở cần chọn lý do (nghỉ, chậm, chất lượng hoặc khác).");
                if (cmd.Reason == HandoverReason.Other && note is null)
                    return Fail("Lý do 'Khác' cần ghi chú bàn giao.");
            }
        }
        if (note?.Length > MaxNoteLength) return Fail($"Ghi chú bàn giao tối đa {MaxNoteLength} ký tự.");
        var assigneeIds = cmd.Lots.Select(l => l.AssigneeUserId).Distinct().ToList();
        // D10: vai trò người nhận lấy theo Series (Producer của Studio vẫn nhận được)
        var members = await SeriesRoles.AssignableRoleMapAsync(_db, workspaceId, chapter.SeriesId, ct);
        var studioProducers = (await SeriesRoles.StudioProducerIdsAsync(_db, workspaceId, ct)).ToHashSet();

        var lots = new List<(StageTaskLot Lot, List<StageTask> Tasks)>();
        foreach (var request in cmd.Lots)
        {
            if (!stages.TryGetValue(request.PipelineStageId, out var stage) || !stage.IsEnabled)
                return Fail($"Công đoạn {request.PipelineStageId} không tồn tại hoặc đang tắt.", ResultErrorCodes.NotFound);
            if (!members.TryGetValue(request.AssigneeUserId, out var role))
                return Fail("Người nhận không phải thành viên đang hoạt động của Workspace.", ResultErrorCodes.Conflict);
            // Producer của Studio có vai khác trong Series vẫn tự nhận được ô duyệt cả chương (quyết định 2026-12-10)
            if (!stage.CanBeHeldBy(role) && studioProducers.Contains(request.AssigneeUserId) && stage.CanBeHeldBy(WorkspaceRole.Producer))
                role = WorkspaceRole.Producer;
            if (!stage.CanBeHeldBy(role))
                return Fail($"Công đoạn '{stage.Name}' cần vai trò {stage.AllowedRole}, người nhận đang là {role}.", ResultErrorCodes.Conflict);

            var lotTasks = tasks.Where(t => request.TaskIds.Contains(t.Id)).ToList();
            if (lotTasks.Any(t => t.PipelineStageId != stage.Id))
                return Fail($"Lô của công đoạn '{stage.Name}' chứa ô của công đoạn khác.");
            // Reassign ("người cứu viện"): chuyển ô chưa nộp sang người khác trong 1 bước; ô đã nộp/duyệt không đổi người được,
            // ô lỗi thời phải qua Impact Review trước (AssignTo xoá cờ lỗi thời).
            if (!cmd.DryRun && lotTasks.FirstOrDefault(t => checks.First(c => c.TaskId == t.Id).Outcome == StageTaskCheckOutcome.Locked)
                    is { } taken)
                return Fail(cmd.Reassign
                    ? $"Ô {taken.Id} đang {taken.Status}{(taken.IsInputOutdated ? " (lỗi thời)" : "")}, không đổi người được."
                    : $"Ô {taken.Id} đang ở trạng thái {taken.Status}, chỉ giao được ô chưa giao.", ResultErrorCodes.Conflict);

            StageTaskLot lot;
            try
            {
                lot = StageTaskLot.Create(chapter.SeriesId, chapter.Id, stage.Id, request.AssigneeUserId, role,
                    cmd.UserId, request.Brief, request.DueDate);
            }
            catch (ArgumentException ex) { return Fail(ex.Message); }
            lots.Add((lot, lotTasks));
        }

        var now = DateTime.UtcNow;
        if (cmd.DryRun)
            return Result<AssignStageTaskLotsResultDto>.Success(new AssignStageTaskLotsResultDto(true, tasks.Count, [], checks));

        var startedIds = tasks.Where(IsHandedOver).Select(t => t.Id).ToHashSet();
        var handover = cmd.Reason is not null && startedIds.Count > 0;
        var newHolder = lots.SelectMany(x => x.Tasks.Select(t => (t.Id, x.Lot.AssigneeUserId))).ToDictionary(x => x.Id, x => x.AssigneeUserId);
        var moves = tasks.Where(t => t.LotId is { } l && oldLots[l].AssigneeUserId != newHolder[t.Id])
            .GroupBy(t => (From: oldLots[t.LotId!.Value].AssigneeUserId, To: newHolder[t.Id]))
            .Select(g => new { g.Key.From, g.Key.To, TaskIds = g.Select(t => t.Id).ToList(), Started = g.Count(t => startedIds.Contains(t.Id)) })
            .ToList();
        // Người đã rời không nhận thông báo về việc không còn của họ
        foreach (var from in moves.Where(_ => cmd.Reason != HandoverReason.MemberLeft).GroupBy(m => m.From))
            _db.Notifications.Add(handover && from.Any(m => m.Started > 0)
                ? TaskGridNotifications.HandedOver(from.Key, chapter.Id, from.Sum(m => m.TaskIds.Count), cmd.Reason!.Value, note)
                : TaskGridNotifications.Unassigned(from.Key, chapter.Id, from.Sum(m => m.TaskIds.Count)));

        var allStages = await TaskGridRules.LoadStagesAsync(_db, chapter.SeriesId, ct);
        foreach (var (lot, lotTasks) in lots)
        {
            lot.CreatedBy = cmd.UserId.ToString();
            _db.StageTaskLots.Add(lot);
            foreach (var task in lotTasks)
            {
                if (IsStarted(task) && KeepsHolder(task)) task.MoveToLot(lot.Id);
                else task.AssignTo(lot.Id, TaskGridRules.PrerequisitesApproved(task, allStages, chapterTasks));
            }
            var takenOver = lotTasks.Count(t => startedIds.Contains(t.Id));
            _db.Notifications.Add(handover && takenOver > 0
                ? TaskGridNotifications.TakenOver(lot, lotTasks.Count, stages[lot.PipelineStageId].Name, cmd.Takeover, note)
                : TaskGridNotifications.Assigned(lot, lotTasks.Count, stages[lot.PipelineStageId].Name));
        }

        if (handover && cmd.Takeover == HandoverTakeover.Restart)
            await RestartFromPreviousStageAsync(tasks.Where(t => startedIds.Contains(t.Id)).ToList(), allStages, chapterTasks, workspaceId, cmd.UserId, ct);

        if (moves.Count > 0)
        {
            if (byEditor)
                foreach (var producerId in (await SeriesRoles.StudioProducerIdsAsync(_db, workspaceId, ct)).Where(id => id != cmd.UserId))
                    _db.Notifications.Add(TaskGridNotifications.HandoverByEditor(producerId, chapter.Id, chapter.ChapterNumber,
                        moves.Sum(m => m.TaskIds.Count)));
            _db.AuditLogs.Add(AuditLog.Create(
                handover ? "HANDOVER_STAGE_TASKS" : "REASSIGN_STAGE_TASKS", nameof(StageTask), chapter.Id.ToString(), workspaceId, cmd.UserId,
                changesJson: JsonSerializer.Serialize(new
                {
                    Moves = moves.Select(m => new { m.From, m.To, m.TaskIds, m.Started }),
                    Reason = cmd.Reason?.ToString(),
                    Note = note,
                    Takeover = handover ? cmd.Takeover.ToString() : null,
                    ByEditor = byEditor
                }),
                details: "ASG-11: moved task grid cells to another holder."));
        }
        // ASG-08: yêu cầu sửa còn mở đi theo ô sang người mới, kể cả ô đang chưa giao vì người cũ đã rời.
        var taskIds = newHolder.Keys.ToList();
        var openRequests = await _db.ChangeRequests
            .Where(c => c.StageTaskId != null && taskIds.Contains(c.StageTaskId.Value)
                && c.Status != ChangeRequestStatus.Verified && c.Status != ChangeRequestStatus.Rejected)
            .ToListAsync(ct);
        foreach (var request in openRequests) request.TransferStageTaskTo(newHolder[request.StageTaskId!.Value]);
        // Người nhận phải có trong SeriesMembers, nếu không vào trang/chương sẽ bị RequireWorkspaceRole chặn 403 (như V2).
        foreach (var (lot, _) in lots.DistinctBy(x => (x.Lot.AssigneeUserId, x.Lot.AssignedRole)))
            await AssignmentRules.EnsureSeriesMemberAsync(_db, chapter.SeriesId, lot.AssigneeUserId, lot.AssignedRole, ct);
        await TaskGridRules.RefreshLotsAsync(_db, oldLotIds, tasks, ct);

        await _db.SaveChangesAsync(ct);
        return Result<AssignStageTaskLotsResultDto>.Success(new AssignStageTaskLotsResultDto(
            false, tasks.Count, lots.Select(x => StageTaskLotDto.From(x.Lot, x.Tasks, now)).ToList()));
    }

    /// <summary>
    /// ASG-11 "làm lại từ bản đã duyệt": mỗi khung của trang nhận một phiên bản artwork mới của công đoạn này, trỏ cùng Asset với
    /// bản mới nhất của công đoạn vẽ tiền đề (đã duyệt, vì ô chỉ bắt đầu được khi tiền đề đã duyệt). Append-only (BR-01): bản nháp
    /// của người cũ vẫn nằm trong lịch sử và khôi phục được. Khung chưa có ảnh ở công đoạn tiền đề thì giữ nguyên.
    /// </summary>
    private async Task RestartFromPreviousStageAsync(
        List<StageTask> cells, IReadOnlyList<PipelineStage> allStages, IReadOnlyList<StageTask> chapterTasks,
        Guid workspaceId, Guid userId, CancellationToken ct)
    {
        foreach (var cell in cells.Where(c => c.PageId != null))
        {
            var stage = allStages.FirstOrDefault(s => s.Id == cell.PipelineStageId);
            if (stage is null) continue;
            // Trang không màu (ColorFirstPages) không có ô Color: đi xuyên qua Color để lấy bản Ink.
            var previous = StageDependencies.DirectPrerequisites(stage, TaskGridRules.StagesForPage(cell.PageId, allStages, chapterTasks))
                .Where(s => s.AllowedRole == WorkspaceRole.Artist).OrderByDescending(s => s.StageOrder).FirstOrDefault();
            if (previous is null) continue;

            var refs = await _db.AssetReferences.AsNoTracking()
                .Where(r => r.PageId == cell.PageId && (r.PipelineStageId == previous.Id || r.PipelineStageId == stage.Id))
                .ToListAsync(ct);
            foreach (var panel in refs.Where(r => r.PipelineStageId == previous.Id).GroupBy(r => r.PanelId))
            {
                var source = panel.MaxBy(r => r.VersionNumber)!;
                var current = refs.Where(r => r.PipelineStageId == stage.Id && r.PanelId == panel.Key).MaxBy(r => r.VersionNumber);
                if (current?.AssetId == source.AssetId) continue;
                var reference = AssetReference.Create(source.AssetId, workspaceId, cell.ChapterId, cell.PageId!.Value, stage.Id,
                    (current?.VersionNumber ?? 0) + 1, current?.LayerType ?? source.LayerType, source.FileName, userId, panel.Key,
                    source.SourceAiSuggestionId, source.SourceAiImageDraftId, source.AiDownloadDraftIds, source.AiDownloadDeclined);
                reference.InheritAiDeclarations(source);
                if (source.AiDraftHashChecked) reference.MarkAiDraftHashChecked();
                reference.CreatedBy = userId.ToString();
                _db.AssetReferences.Add(reference);
            }
        }
    }
}

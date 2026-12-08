using System.Text.Json;
using MediatR;
using PanelForge.Application.Features.AiImages.Common;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Application.Features.Assignments.Models;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.TaskGrid.Commands.SubmitStageTasks;

/// <summary>
/// Người nhận nộp một danh sách ô (không khoá theo cả lô), tất cả hoặc không. Công đoạn có cổng duyệt → Submitted,
/// không có → tự duyệt. Mỗi ô ghi một <see cref="StageTaskSubmission"/> chụp các AssetReference mới nhất của ô (BR-01).
/// Ô còn Submitted (Editor chưa mở duyệt) được nộp bản mới: lần nộp đang chờ chuyển Superseded, không xoá (BR-27, chốt 2026-12-03).
/// <paramref name="AiBackgroundAnswers"/>: trả lời "Bản này có giữ nền AI không?" cho các panel hệ thống hỏi ở bước vẽ cuối (TASK-425.29).
/// </summary>
public sealed record SubmitStageTasksCommand(Guid ChapterId, IReadOnlyList<Guid> TaskIds, Guid UserId,
    IReadOnlyList<AiBackgroundAnswerDto>? AiBackgroundAnswers = null)
    : IRequest<Result<IReadOnlyList<StageTaskDto>>>, ITransactionalCommand;

public sealed class SubmitStageTasksCommandHandler : IRequestHandler<SubmitStageTasksCommand, Result<IReadOnlyList<StageTaskDto>>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IPageRepository _pages;
    private readonly IAssetStorage _storage;
    private readonly IImageThumbnailer _images;

    public SubmitStageTasksCommandHandler(IPanelForgeDbContext db, IPageRepository pages, IAssetStorage storage, IImageThumbnailer images)
    {
        _db = db;
        _pages = pages;
        _storage = storage;
        _images = images;
    }

    public async Task<Result<IReadOnlyList<StageTaskDto>>> Handle(SubmitStageTasksCommand cmd, CancellationToken ct)
    {
        static Result<IReadOnlyList<StageTaskDto>> Fail(string msg, string code = ResultErrorCodes.Validation) =>
            Result<IReadOnlyList<StageTaskDto>>.Failure(msg, code);

        var ids = cmd.TaskIds.Distinct().ToList();
        if (ids.Count == 0) return Fail("Cần ít nhất một ô để nộp.");

        var chapter = await _db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null) return Fail($"Chapter {cmd.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);
        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked) return Fail(locked, ResultErrorCodes.Conflict);

        if (await TaskGridRules.LockEditableChapterAsync(_db, chapter.Id, ct) is { } nowLocked)
            return Fail(nowLocked, ResultErrorCodes.Conflict);

        var chapterTasks = await _db.StageTasks.Where(t => t.ChapterId == chapter.Id).ToListAsync(ct);
        var tasks = chapterTasks.Where(t => ids.Contains(t.Id)).ToList();
        if (tasks.Count != ids.Count) return Fail("Có ô không thuộc chương này.", ResultErrorCodes.NotFound);

        var assigneeByLot = await TaskGridNotifications.AssigneesByLotAsync(_db, tasks, ct);
        if (tasks.Any(t => t.LotId is not { } lotId || assigneeByLot.GetValueOrDefault(lotId) != cmd.UserId))
            return Fail("Chỉ nộp được ô mình được giao.", ResultErrorCodes.Forbidden);
        // Báo đúng lý do trước khi kiểm bài: Editor đã mở duyệt thì bản đang chờ là bản được duyệt, không nộp chồng
        if (tasks.Any(t => t.Status == StageTaskStatus.UnderReview))
            return Fail(StageTask.ResubmitUnderReviewMessage, ResultErrorCodes.Conflict);

        var stages = await TaskGridRules.LoadStagesAsync(_db, chapter.SeriesId, ct);
        var gateByStage = stages.ToDictionary(s => s.Id, s => s.IsApprovalGate);

        // Ảnh chụp lúc nộp: ô cấp Trang lấy trang của nó, ô cấp Chương lấy mọi trang còn sống của chương
        var chapterPageIds = await _db.Pages.AsNoTracking().Where(p => p.ChapterId == chapter.Id).Select(p => p.Id).ToListAsync(ct);
        var chapterPanels = await _db.Panels.AsNoTracking().Where(p => chapterPageIds.Contains(p.PageId)).ToListAsync(ct);
        var alivePanelIds = chapterPanels.Select(p => p.Id).ToList();
        var taskIds = tasks.Select(t => t.Id).ToList();

        // Điều kiện nộp như V2 (CF2, BR-05, BR-20): ô cấp Trang của Artist cần panel + artwork đủ, của Letterer cần chữ hợp lệ.
        var lotIds = tasks.Select(t => t.LotId!.Value).Distinct().ToList();
        var roleByLot = await _db.StageTaskLots.AsNoTracking().Where(l => lotIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => l.AssignedRole, ct);
        var blocked = new List<(int Page, string Reason)>();
        foreach (var task in tasks.Where(t => t.PageId != null))
        {
            var pageNumber = await _db.Pages.AsNoTracking().Where(p => p.Id == task.PageId).Select(p => p.PageNumber).FirstOrDefaultAsync(ct);
            var rejectedAt = await _db.StageTaskSubmissions.AsNoTracking()
                .Where(s => s.StageTaskId == task.Id && s.Status == SubmissionStatus.Rejected)
                .OrderByDescending(s => s.AttemptNumber).Select(s => s.DecidedAt).FirstOrDefaultAsync(ct);
            var role = roleByLot.GetValueOrDefault(task.LotId!.Value);
            // BR-31: Artist giữ ô Lettering → kiểm bóng thoại như Letterer, không bắt ảnh
            if (role == WorkspaceRole.Artist && await StageProgressRules.IsLetteringStageAsync(_db, task.PipelineStageId, ct))
                role = WorkspaceRole.Letterer;
            var reason = role switch
            {
                WorkspaceRole.Artist => await StageProgressRules.ArtworkBlockReasonAsync(
                    _db, task.PipelineStageId, chapterPanels.Where(p => p.PageId == task.PageId).ToList(), rejectedAt, ct),
                WorkspaceRole.Letterer => await StageProgressRules.LetteringPagesBlockReasonAsync(_db, _pages, [task.PageId!.Value], ct),
                _ => null
            };
            var stage = stages.FirstOrDefault(s => s.Id == task.PipelineStageId);
            if (reason is null && role == WorkspaceRole.Artist && stage is not null && !TaskGridRules.IsLaterArtStage(stage, stages))
                reason = await StageProgressRules.ScriptCoverageBlockReasonAsync(
                    _db, chapter.Id, chapterPanels.Where(p => p.PageId == task.PageId).ToList(), ct);
            if (reason is null && role == WorkspaceRole.Artist)
                reason = await AiImageProvenanceRules.ColoredAiArtworkReasonAsync(_db, _storage, _images, task.PipelineStageId, [task.PageId!.Value], ct);
            if (reason is not null) blocked.Add((pageNumber, reason));
        }
        // Tất cả hoặc không, nhưng báo đủ mọi trang chưa đạt để người làm sửa một lượt
        if (blocked.Count > 0)
            return Fail(string.Join("\n", blocked.OrderBy(b => b.Page).Select(b => $"Trang {b.Page}: {b.Reason}")),
                ResultErrorCodes.Conflict);
        // Quy tắc nhãn AI (KE_HOACH mục 4, TASK-425.29): panel từng dùng ảnh "chỉ nền" AI phải khai báo giữ nền AI ở bước vẽ cuối
        var background = await AiImageProvenanceRules.AiBackgroundCheckAsync(_db, tasks, stages, chapterPanels, ct);
        var answers = (cmd.AiBackgroundAnswers ?? []).GroupBy(a => a.PanelId).ToDictionary(g => g.Key, g => g.Last().Kept);
        var unanswered = background.Questions.Where(q => !answers.ContainsKey(q.PanelId)).ToList();
        if (unanswered.Count > 0)
            return Fail("Cần trả lời \"Bản này có giữ nền AI không?\" cho: "
                        + string.Join(", ", unanswered.Select(q => $"trang {q.PageNumber} panel {q.PanelNumber}")) + ".");
        var keptPages = background.KeptPageIds;
        if (background.Questions.Count > 0)
        {
            var versionIds = background.Questions.Select(q => q.AssetReferenceId).Distinct().ToList();
            var versions = await _db.AssetReferences.Where(r => versionIds.Contains(r.Id)).ToListAsync(ct);
            foreach (var version in versions)
            {
                var kept = background.Questions.Where(q => q.AssetReferenceId == version.Id).Any(q => answers[q.PanelId]);
                version.AnswerAiBackground(kept, cmd.UserId);
                version.UpdatedBy = cmd.UserId.ToString();
                if (kept) keptPages.Add(version.PageId);
            }
        }
        var finalPixelStageId = AiImageProvenanceRules.FinalPixelStage(stages)?.Id;

        var attempts = await _db.StageTaskSubmissions.AsNoTracking().Where(s => taskIds.Contains(s.StageTaskId))
            .GroupBy(s => s.StageTaskId).Select(g => new { g.Key, Max = g.Max(s => s.AttemptNumber) })
            .ToDictionaryAsync(x => x.Key, x => x.Max, ct);
        // BR-01: lần nộp phải dựng lại được: bố cục Panel, version canvas (lớp chữ) và bản kịch bản chương đã commit
        // Bản đã đóng băng (Gate 1) là bản người làm vẽ theo; bản mới nhất có thể là nháp Writer đang sửa sau khi mở băng
        var scriptVersionId = chapter.FrozenScriptVersionId ?? await _db.ScriptVersions.AsNoTracking()
            .Where(v => v.ChapterId == chapter.Id)
            .OrderByDescending(v => v.VersionNumber).Select(v => (Guid?)v.Id).FirstOrDefaultAsync(ct);
        var canvasVersionByPage = new Dictionary<Guid, long>();
        var replacedIds = tasks.Where(t => t.Status == StageTaskStatus.Submitted)
            .Select(t => t.CurrentSubmissionId).OfType<Guid>().ToList();
        var replacedByTask = replacedIds.Count == 0
            ? new Dictionary<Guid, StageTaskSubmission>()
            : await _db.StageTaskSubmissions
                .Where(s => replacedIds.Contains(s.Id) && s.Status == SubmissionStatus.Pending)
                .ToDictionaryAsync(s => s.StageTaskId, ct);

        var autoApproved = new List<StageTask>();
        AiReviewMode? aiMode = null;
        foreach (var task in tasks)
        {
            List<Guid> taskPages = task.PageId is { } pageId ? [pageId] : chapterPageIds;
            // Luật 2 (KE_HOACH_AI_SINH_ANH): ô ở bước tự thông qua có ảnh AI → Editor phải thấy: giữ chờ duyệt (mặc định),
            // hoặc Series để PassWithMark thì cho qua kèm dấu, Editor xác nhận gộp trước cổng kế tiếp (TASK-425.22)
            var gate = gateByStage.GetValueOrDefault(task.PipelineStageId);
            // Khai báo giữ nền AI ở bước vẽ cuối cũng là "bước có AI" (tính trong bộ nhớ: câu trả lời vừa ghi chưa lưu)
            var ai = !gate && ((task.PipelineStageId == finalPixelStageId && taskPages.Any(keptPages.Contains))
                               || await AiImageProvenanceRules.HasAiArtworkAsync(_db, task.PipelineStageId, taskPages, ct));
            if (ai) aiMode ??= await _db.Series.AsNoTracking().Where(s => s.Id == chapter.SeriesId).Select(s => s.AiReviewMode).FirstOrDefaultAsync(ct);
            var aiMarked = ai && aiMode == AiReviewMode.PassWithMark && AiImageProvenanceRules.HasOpenGateAhead(task, stages, chapterTasks);
            var gated = gate || (ai && !aiMarked);
            var artwork = await ChangeRequestRules.LatestArtworkIdsAsync(_db, task.PipelineStageId, taskPages, alivePanelIds, ct);
            foreach (var page in taskPages.Where(p => !canvasVersionByPage.ContainsKey(p)).ToList())
                canvasVersionByPage[page] = await _pages.GetStreamVersionAsync(page, ct);
            var submission = StageTaskSubmission.Create(task.Id, chapter.Id, cmd.UserId,
                attempts.GetValueOrDefault(task.Id) + 1, artwork, autoApproved: !gated,
                panelLayoutJson: SubmissionPanelDto.Serialize(chapterPanels.Where(p => taskPages.Contains(p.PageId))),
                canvasVersionsJson: JsonSerializer.Serialize(taskPages.ToDictionary(p => p, p => canvasVersionByPage[p])),
                scriptVersionId: scriptVersionId, aiMarked: aiMarked);
            var replaced = replacedByTask.GetValueOrDefault(task.Id);
            if (replaced is not null && IsSameWork(replaced, submission))
                return Fail("Chưa có gì mới so với bản đang chờ duyệt; tải bản sửa lên rồi mới nộp bản mới.", ResultErrorCodes.Conflict);
            try { task.Submit(submission.Id, gated); }
            catch (InvalidOperationException ex) { return Fail(ex.Message, ResultErrorCodes.Conflict); }
            replaced?.Supersede();

            submission.CreatedBy = task.UpdatedBy = cmd.UserId.ToString();
            _db.StageTaskSubmissions.Add(submission);
            if (!gated) autoApproved.Add(task);
        }

        await TaskGridRules.ResolveOpenChangeRequestsAsync(_db, tasks.Select(t => t.Id).ToList(), ct);

        if (autoApproved.Count > 0)
        {
            await TaskGridNotifications.AddReadyAsync(_db, autoApproved, stages, chapterTasks, chapter.Id, ct);
            await TaskGridAutomation.AssignNextStagesAsync(_db, chapter, autoApproved, stages, chapterTasks, ct);
        }

        // Có ô cần duyệt: báo Editor (không có Editor thì Producer), trừ chính người nộp; một thông báo cho cả lần nộp
        var waitingCells = tasks.Where(t => t.Status == StageTaskStatus.Submitted).ToList();
        if (waitingCells.Count > 0)
        {
            var workspaceId = await _db.Series.AsNoTracking().Where(s => s.Id == chapter.SeriesId).Select(s => s.WorkspaceId).FirstOrDefaultAsync(ct);
            var routeReview = await _db.WorkspaceAutomationSettings.AsNoTracking()
                .AnyAsync(s => s.WorkspaceId == workspaceId && s.AutoRouteReview, ct);
            var ownerId = routeReview
                ? await _db.StudioWorkspaces.AsNoTracking().Where(w => w.Id == workspaceId).Select(w => w.OwnerId).FirstOrDefaultAsync(ct)
                : Guid.Empty;
            // R2 bật: mỗi ô một người được gợi ý, chỉ báo người đó (gom theo người nhận). Không có ai thì báo như cũ.
            if (routeReview && await TaskGridRules.SuggestReviewersAsync(_db, workspaceId, ownerId, cmd.UserId, waitingCells, ct))
                foreach (var group in waitingCells.GroupBy(t => t.ReviewerUserId!.Value))
                    _db.Notifications.Add(TaskGridNotifications.Submitted(group.Key, chapter.Id, chapter.ChapterNumber, group.Count()));
            else
                foreach (var reviewerId in await AssignmentRules.ReviewerUserIdsAsync(_db, workspaceId, chapter.SeriesId, cmd.UserId, ct))
                    _db.Notifications.Add(TaskGridNotifications.Submitted(reviewerId, chapter.Id, chapter.ChapterNumber, waitingCells.Count));
        }
        await TaskGridRules.RefreshLotsAsync(_db, tasks.Select(t => t.LotId), tasks, ct);
        await _db.SaveChangesAsync(ct);
        if (autoApproved.Count > 0) await TaskGridAutomation.NudgeChapterLockAsync(_db, chapter, ct);
        return Result<IReadOnlyList<StageTaskDto>>.Success(
            await TaskGridRules.WithSummaryAsync(_db, tasks.Select(t => StageTaskDto.From(t, cmd.UserId, isStartable: false)), ct));
    }

    /// <summary>Bản nộp lại trùng bản đang chờ: cùng các phiên bản artwork và cùng version lớp chữ của các trang.
    /// So JSON theo nội dung: cột canvas_versions_json là jsonb nên PostgreSQL trả lại chuỗi đã chuẩn hoá (khoảng trắng, thứ tự key).</summary>
    private static bool IsSameWork(StageTaskSubmission pending, StageTaskSubmission next) =>
        pending.ArtworkReferenceIds.ToHashSet().SetEquals(next.ArtworkReferenceIds) &&
        System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse(pending.CanvasVersionsJson),
            System.Text.Json.Nodes.JsonNode.Parse(next.CanvasVersionsJson));
}

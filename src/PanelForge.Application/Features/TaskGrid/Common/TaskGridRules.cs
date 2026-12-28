using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.TaskGrid.Common;

internal static class TaskGridRules
{
    /// <summary>
    /// IMP-2.3 (BR-12): lấy khoá chương rồi đọc lại trạng thái. Chương có thể vừa được duyệt/khoá trong lúc lượt này chờ
    /// khoá, nên lần kiểm trước khi khoá không đủ. Trả lý do khi chương không còn sửa được.
    /// </summary>
    public static async Task<string?> LockEditableChapterAsync(IPanelForgeDbContext db, Guid chapterId, CancellationToken ct)
    {
        await db.LockChapterAsync(chapterId, ct);
        var chapter = await db.Chapters.AsNoTracking().FirstAsync(c => c.Id == chapterId, ct);
        return AssignmentRules.ChapterNotEditableReason(chapter);
    }

    /// <summary>Công đoạn (đang bật và đã tắt) của pipeline Series, theo thứ tự.</summary>
    /// <summary>Công đoạn vẽ sau công đoạn vẽ đầu tiên (Ink, Color…): trước nó đã có công đoạn Artist đang bật cùng quy trình.</summary>
    public static bool IsLaterArtStage(PipelineStage stage, IEnumerable<PipelineStage> stages) =>
        stage.AllowedRole == WorkspaceRole.Artist && stages.Any(s =>
            s.IsEnabled && s.AllowedRole == WorkspaceRole.Artist && s.Id != stage.Id &&
            s.PipelineDefinitionId == stage.PipelineDefinitionId && s.StageOrder < stage.StageOrder);

    /// <summary>Owner của Studio hoặc Producer Active ở cấp Studio (D10).</summary>
    public static async Task<bool> IsStudioProducerAsync(IPanelForgeDbContext db, Guid workspaceId, Guid userId, CancellationToken ct) =>
        await db.StudioWorkspaces.AsNoTracking().AnyAsync(w => w.Id == workspaceId && w.OwnerId == userId, ct)
        || await db.WorkspaceMembers.AsNoTracking().AnyAsync(m => m.WorkspaceId == workspaceId && m.UserId == userId
            && m.Status == WorkspaceMemberStatus.Active && m.Role == WorkspaceRole.Producer, ct);

    /// <summary>
    /// ASG-11/12: Editor của Series điều phối (đổi người, Impact Review) ở công đoạn mình duyệt, tức công đoạn có cổng duyệt.
    /// Producer điều phối mọi công đoạn.
    /// </summary>
    public static async Task<bool> IsSeriesEditorAsync(
        IPanelForgeDbContext db, Guid workspaceId, Guid seriesId, Guid userId, CancellationToken ct) =>
        await SeriesCapabilities.HasRoleAsync(db, workspaceId, seriesId, userId, WorkspaceRole.Editor, ct);

    public static async Task<List<PipelineStage>> LoadStagesAsync(IPanelForgeDbContext db, Guid seriesId, CancellationToken ct)
    {
        var pipelineIds = await db.PipelineDefinitions.AsNoTracking()
            .Where(d => d.SeriesId == seriesId).Select(d => d.Id).ToListAsync(ct);
        return await db.PipelineStages.AsNoTracking()
            .Where(s => pipelineIds.Contains(s.PipelineDefinitionId))
            .OrderBy(s => s.StageOrder)
            .ToListAsync(ct);
    }

    /// <summary>
    /// Mọi ô tiền đề trực tiếp (BR-19, theo nhánh) đã Approved và không mang cờ lỗi thời.
    /// Ô cấp Trang chờ ô cùng trang (hoặc ô cấp Chương) của công đoạn trước; ô cấp Chương chờ mọi ô chưa huỷ của công đoạn trước.
    /// Công đoạn trước chưa sinh ô nào thì coi như chưa xong.
    /// </summary>
    public static bool PrerequisitesApproved(StageTask task, IReadOnlyList<PipelineStage> stages, IReadOnlyList<StageTask> chapterTasks)
    {
        var stage = stages.FirstOrDefault(s => s.Id == task.PipelineStageId);
        if (stage is null) return false;

        if (task.PageId is { } pageId) return PrerequisitesApprovedOn(stage, pageId, StagesForPage(pageId, stages, chapterTasks), chapterTasks);

        // Ô cấp Chương: xét từng trang theo công đoạn của trang đó (trang không màu chờ Ink, trang màu chờ Color).
        var pageIds = LivePageCells(chapterTasks).Select(t => t.PageId!.Value).Distinct().ToList();
        if (pageIds.Count == 0) return PrerequisitesApprovedOn(stage, null, stages, chapterTasks);
        return pageIds.All(p => PrerequisitesApprovedOn(stage, p, StagesForPage(p, stages, chapterTasks), chapterTasks));
    }

    private static bool PrerequisitesApprovedOn(PipelineStage stage, Guid? pageId, IReadOnlyList<PipelineStage> stages,
        IReadOnlyList<StageTask> chapterTasks)
    {
        foreach (var prerequisite in StageDependencies.DirectPrerequisites(stage, stages))
        {
            var cells = chapterTasks.Where(t => t.PipelineStageId == prerequisite.Id && t.Status != StageTaskStatus.Cancelled);
            var needed = (pageId is { } p ? cells.Where(t => t.PageId == p || t.PageId == null) : cells).ToList();
            if (needed.Count == 0) return false;
            if (needed.Any(t => t.Status != StageTaskStatus.Approved || t.IsInputOutdated)) return false;
        }
        return true;
    }

    /// <summary>
    /// TASK-53: công đoạn của <paramref name="pageId"/> sau khi bỏ công đoạn cấp Trang chỉ áp dụng cho một số trang
    /// (vd. Color khi chỉ N trang đầu có màu): có ô ở trang khác nhưng không có ô ở trang này. Công đoạn bị bỏ được
    /// đi xuyên qua như công đoạn tắt (BR-19), nên Letter của trang không màu ghép với Ink thay vì chờ Color mãi.
    /// Công đoạn chưa sinh ô ở trang nào thì giữ lại (vẫn coi như chưa xong). <paramref name="pageId"/> null = giữ nguyên.
    /// </summary>
    public static IReadOnlyList<PipelineStage> StagesForPage(Guid? pageId, IReadOnlyList<PipelineStage> stages,
        IReadOnlyList<StageTask> chapterTasks)
    {
        if (pageId is not { } pid) return stages;
        var live = LivePageCells(chapterTasks).ToList();
        var skipped = stages
            .Where(s => s.AssignmentGranularity != WorkflowEntityType.Chapter
                        && live.Any(t => t.PipelineStageId == s.Id)
                        && !live.Any(t => t.PipelineStageId == s.Id && t.PageId == pid))
            .Select(s => s.Id)
            .ToHashSet();
        return skipped.Count == 0 ? stages : stages.Where(s => !skipped.Contains(s.Id)).ToList();
    }

    private static IEnumerable<StageTask> LivePageCells(IEnumerable<StageTask> chapterTasks) =>
        chapterTasks.Where(t => t.Status != StageTaskStatus.Cancelled && t.PageId != null);

    /// <summary>Định dạng danh sách số trang thành dải gọn, vd [3, 4, 5, 8] → "3-5, 8".</summary>
    public static string FormatPages(IEnumerable<int> pageNumbers)
    {
        var sorted = pageNumbers.Distinct().OrderBy(n => n).ToList();
        if (sorted.Count == 0) return "";
        var parts = new List<string>();
        var start = sorted[0];
        var prev = sorted[0];
        for (var i = 1; i < sorted.Count; i++)
        {
            if (sorted[i] == prev + 1) { prev = sorted[i]; continue; }
            parts.Add(start == prev ? $"{start}" : $"{start}-{prev}");
            start = prev = sorted[i];
        }
        parts.Add(start == prev ? $"{start}" : $"{start}-{prev}");
        return string.Join(", ", parts);
    }

    /// <summary>
    /// Gate 2 ghép (Module 3 mục 1): ô bước cuối của một nhánh chỉ được duyệt khi bước cuối các nhánh song song của cùng trang
    /// (hoặc ô cấp Chương của chúng) đã nộp, đang duyệt hoặc đã duyệt, để Editor xem trang có cả tranh lẫn chữ.
    /// Trả tên công đoạn còn chờ, hoặc null nếu đã đủ.
    /// </summary>
    public static string? AwaitingSiblingBranch(StageTask task, IReadOnlyList<PipelineStage> stages, IReadOnlyList<StageTask> chapterTasks)
    {
        stages = StagesForPage(task.PageId, stages, chapterTasks);
        var stage = stages.FirstOrDefault(s => s.Id == task.PipelineStageId);
        if (stage is null) return null;

        foreach (var sibling in RequiredReviewSiblings(stage, stages))
        {
            var cells = chapterTasks.Where(t => t.PipelineStageId == sibling.Id && t.Status != StageTaskStatus.Cancelled
                                                && (task.PageId is null || t.PageId == task.PageId || t.PageId == null)).ToList();
            if (cells.Count == 0 || cells.Any(t => t.Status is not (StageTaskStatus.Submitted or StageTaskStatus.UnderReview
                    or StageTaskStatus.Approved)))
                return sibling.Name;
        }
        return null;
    }

    /// <summary>
    /// Duyệt Final chờ đủ nhánh tranh (Ink/Color) lẫn Letter của trang (Kiên chốt 04/12): Letter không còn được duyệt riêng
    /// trên nền Pencil.
    /// </summary>
    private static IEnumerable<PipelineStage> RequiredReviewSiblings(PipelineStage stage, IReadOnlyList<PipelineStage> stages) =>
        StageDependencies.SiblingBranchEnds(stage, stages);

    /// <summary>
    /// Ô hạ nguồn (bắc cầu theo BR-19) của <paramref name="task"/>, chưa huỷ: cùng trang, hoặc một bên là ô cấp Chương.
    /// Dùng khi mở lại ô để gắn cờ đầu vào lỗi thời.
    /// </summary>
    public static List<StageTask> Downstream(StageTask task, IReadOnlyList<PipelineStage> stages, IReadOnlyList<StageTask> chapterTasks)
    {
        stages = StagesForPage(task.PageId, stages, chapterTasks);
        var reached = new HashSet<Guid> { task.PipelineStageId };
        var queue = new Queue<Guid>(reached);
        while (queue.TryDequeue(out var current))
            foreach (var s in stages.Where(s => s.IsEnabled && !reached.Contains(s.Id)
                         && StageDependencies.DirectPrerequisites(s, stages).Any(p => p.Id == current)).ToList())
            {
                reached.Add(s.Id);
                queue.Enqueue(s.Id);
            }
        reached.Remove(task.PipelineStageId);

        return chapterTasks.Where(t => t.Id != task.Id && t.Status != StageTaskStatus.Cancelled
                && reached.Contains(t.PipelineStageId)
                && (task.PageId is null || t.PageId is null || t.PageId == task.PageId))
            .ToList();
    }

    /// <summary>
    /// Các ô hạ nguồn (bắc cầu theo BR-19) của toàn bộ ô đang hoạt động trong <paramref name="lotId"/>,
    /// không gồm ô thuộc chính lô đó.
    /// </summary>
    public static List<StageTask> DownstreamTasksForLot(Guid lotId, IReadOnlyList<PipelineStage> stages, IReadOnlyList<StageTask> chapterTasks) =>
        chapterTasks
            .Where(t => t.LotId == lotId && t.Status != StageTaskStatus.Cancelled)
            .SelectMany(t => Downstream(t, stages, chapterTasks))
            .Where(t => t.LotId != lotId)
            .DistinctBy(t => t.Id)
            .ToList();

    /// <summary>Theo ô: nhận xét của lần bị yêu cầu sửa gần nhất và số lần đã nộp (để người làm thấy ngay cần sửa gì).</summary>
    public static async Task<Dictionary<Guid, (string? Comment, int Attempts)>> SubmissionSummaryAsync(
        IPanelForgeDbContext db, IReadOnlyCollection<Guid> taskIds, CancellationToken ct)
    {
        var rows = await db.StageTaskSubmissions.AsNoTracking()
            .Where(s => taskIds.Contains(s.StageTaskId))
            .Select(s => new { s.StageTaskId, s.AttemptNumber, s.Status, s.DecisionComment })
            .ToListAsync(ct);
        return rows.GroupBy(r => r.StageTaskId).ToDictionary(g => g.Key, g => (
            g.Where(r => r.Status == SubmissionStatus.Rejected).OrderByDescending(r => r.AttemptNumber).FirstOrDefault()?.DecisionComment,
            g.Max(r => r.AttemptNumber)));
    }

    /// <summary>Gắn nhận xét lần sửa gần nhất + số lần nộp vào DTO trả về của các lệnh ghi (để FE khỏi phải tải lại lưới).</summary>
    public static async Task<IReadOnlyList<Models.StageTaskDto>> WithSummaryAsync(
        IPanelForgeDbContext db, IEnumerable<Models.StageTaskDto> dtos, CancellationToken ct)
    {
        var list = dtos.ToList();
        var summary = await SubmissionSummaryAsync(db, list.Select(d => d.Id).ToList(), ct);
        return list.Select(d => summary.TryGetValue(d.Id, out var s)
            ? d with { LastDecisionComment = s.Comment, AttemptCount = s.Attempts } : d).ToList();
    }

    /// <summary>Ô chưa xong (chưa duyệt, chưa huỷ) thuộc lô của người dùng; <paramref name="seriesIds"/> null = mọi Series.</summary>
    public static IQueryable<StageTask> UnfinishedCellsOf(
        IPanelForgeDbContext db, Guid userId, IReadOnlyCollection<Guid>? seriesIds, WorkspaceRole? role = null) =>
        from t in db.StageTasks
        join l in db.StageTaskLots on t.LotId equals (Guid?)l.Id
        where l.AssigneeUserId == userId && (role == null || l.AssignedRole == role)
              && (seriesIds == null || seriesIds.Contains(t.SeriesId))
              && t.Status != StageTaskStatus.Approved && t.Status != StageTaskStatus.Cancelled
        select t;

    /// <summary>
    /// Thành viên rời Workspace: ô chưa nộp của họ về Unassigned để Producer giao lại; ô đã nộp/đang duyệt giữ nguyên
    /// để Editor vẫn chấm được bài (BR-01: không bỏ thành quả). Báo Editor các chương còn sửa được; Producer và Owner nhận một
    /// thông báo gộp mọi loại việc ở <see cref="MemberWork.Common.MemberWorkRelease"/>. Trả các ô vừa về chưa giao.
    /// </summary>
    public static async Task<List<StageTask>> ReleaseMemberCellsAsync(
        IPanelForgeDbContext db, Guid userId, Guid workspaceId, IReadOnlyCollection<Guid> seriesIds, CancellationToken ct)
    {
        var cells = await UnfinishedCellsOf(db, userId, seriesIds)
            .Where(t => t.Status == StageTaskStatus.Assigned || t.Status == StageTaskStatus.InProgress ||
                        t.Status == StageTaskStatus.ReworkRequired)
            .ToListAsync(ct);
        var lotIds = cells.Select(c => c.LotId).ToList();
        foreach (var c in cells) c.Unassign();
        await RefreshLotsAsync(db, lotIds, cells, ct);
        if (cells.Count == 0) return cells;

        var seriesEditors = await db.SeriesWorkSlots.AsNoTracking()
            .Where(sm => seriesIds.Contains(sm.SeriesId) && sm.EndedAt == null && sm.WorkType == WorkType.Review
                         && sm.UserId != userId
                         && db.WorkspaceMembers.Any(m => m.WorkspaceId == workspaceId && m.UserId == sm.UserId
                                                         && m.Status == WorkspaceMemberStatus.Active))
            .Select(sm => new { sm.SeriesId, sm.UserId }).Distinct().ToListAsync(ct);
        var chapterIds = cells.Select(c => c.ChapterId).Distinct().ToList();
        var chapters = await db.Chapters.AsNoTracking().Where(c => chapterIds.Contains(c.Id)).ToListAsync(ct);
        foreach (var chapter in chapters.Where(c => c.IsContentEditable))
            foreach (var editor in seriesEditors.Where(e => e.SeriesId == chapter.SeriesId))
                db.Notifications.Add(TaskGridNotifications.NeedsReassign(
                    editor.UserId, chapter.Id, chapter.ChapterNumber, cells.Count(c => c.ChapterId == chapter.Id)));
        return cells;
    }

    /// <summary>
    /// N5: người dùng thôi là Editor (rời Studio hoặc đổi vai trò). Bỏ gợi ý người duyệt trên ô Submitted và trả ô
    /// UnderReview của họ về hàng đợi Submitted để Editor khác nhận. Trả số ô đang duyệt dở vừa về hàng đợi.
    /// </summary>
    public static async Task<int> ReleaseReviewerAsync(IPanelForgeDbContext db, Guid userId, IReadOnlyCollection<Guid> seriesIds, CancellationToken ct)
    {
        var cells = await db.StageTasks
            .Where(t => t.ReviewerUserId == userId && seriesIds.Contains(t.SeriesId)
                        && (t.Status == StageTaskStatus.Submitted || t.Status == StageTaskStatus.UnderReview))
            .ToListAsync(ct);
        var released = cells.Count(c => c.Status == StageTaskStatus.UnderReview);
        foreach (var c in cells)
        {
            if (c.Status == StageTaskStatus.UnderReview) c.ReleaseReview();
            else c.ClearSuggestedReviewer();
        }
        return released;
    }

    /// <summary>
    /// R2: gợi ý một người duyệt cho mỗi ô vừa nộp (đang Submitted). Ứng viên là Editor Active, không có thì Producer Active
    /// và Owner; luôn khác người nộp (BR-06; Submit chỉ nhận ô của chính người nộp nên đó cũng là người giữ lô).
    /// Chọn người đang có ít ô Submitted + UnderReview nhất, tính cả các ô vừa gợi ý trong lần này.
    /// Trả false khi không có ứng viên (giữ cách báo cũ).
    /// </summary>
    public static async Task<bool> SuggestReviewersAsync(
        IPanelForgeDbContext db, Guid workspaceId, Guid ownerId, Guid submitterId, IReadOnlyList<StageTask> cells, CancellationToken ct)
    {
        if (cells.Count == 0) return false;
        // D10: Editor của Series chứa các ô; chưa có thì Producer của Studio
        var chapterId = cells[0].ChapterId;
        var seriesId = await db.Chapters.AsNoTracking().Where(c => c.Id == chapterId).Select(c => c.SeriesId).FirstAsync(ct);
        var candidates = (await SeriesCapabilities.UserIdsWithRoleAsync(db, workspaceId, seriesId, WorkspaceRole.Editor, ct))
            .Where(id => id != submitterId).ToList();
        if (candidates.Count == 0)
            candidates = (await SeriesCapabilities.StudioProducerIdsAsync(db, workspaceId, ct)).Append(ownerId)
                .Where(id => id != submitterId && id != Guid.Empty).Distinct().ToList();
        // Plan 41: không gợi ý người đang giữ Vẽ/Chữ/Dịch ở Series
        candidates = [.. await WorkConflictValidator.EligibleUserIdsAsync(db, seriesId, candidates, WorkspaceRole.Editor, ct, chapterId)];
        if (candidates.Count == 0) return false;

        var cellIds = cells.Select(c => c.Id).ToList();
        var counts = await db.StageTasks.AsNoTracking()
            .Where(t => t.ReviewerUserId != null && candidates.Contains(t.ReviewerUserId.Value) && !cellIds.Contains(t.Id)
                        && (t.Status == StageTaskStatus.Submitted || t.Status == StageTaskStatus.UnderReview))
            .GroupBy(t => t.ReviewerUserId!.Value).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var load = candidates.ToDictionary(id => id, id => counts.GetValueOrDefault(id));

        foreach (var cell in cells)
        {
            // ponytail: hoà tải thì lấy theo Guid cho ổn định; cần công bằng hơn thì thêm mốc "lần cuối được gợi ý"
            var pick = load.OrderBy(kv => kv.Value).ThenBy(kv => kv.Key).First().Key;
            cell.SuggestReviewer(pick);
            load[pick]++;
        }
        return true;
    }

    /// <summary>Lần nộp đang chờ quyết định của ô (theo CurrentSubmissionId), hoặc null.</summary>
    /// <summary>REV-02: nộp lại ô là báo đã sửa mọi phiếu sửa đang mở của ô (Open → Resolved).</summary>
    public static async Task ResolveOpenChangeRequestsAsync(IPanelForgeDbContext db, IReadOnlyCollection<Guid> taskIds, CancellationToken ct)
    {
        var open = await db.ChangeRequests.Where(c => c.StageTaskId != null && taskIds.Contains(c.StageTaskId.Value) &&
                                                      c.Status == ChangeRequestStatus.Open).ToListAsync(ct);
        foreach (var cr in open) cr.Resolve("Đã sửa trong lần nộp lại.");
    }

    /// <summary>
    /// Ô mà một lần duyệt ô có cổng xác nhận (Gate 2 ghép): chính ô và ô cuối nhánh song song cùng trang, vì phiếu sửa lớp Chữ
    /// từ lần duyệt trang được gửi sang ô làm chữ.
    /// </summary>
    public static List<Guid> ReviewScope(StageTask task, IReadOnlyList<PipelineStage> stages, IReadOnlyList<StageTask> chapterTasks)
    {
        var ids = new List<Guid> { task.Id };
        if (stages.FirstOrDefault(s => s.Id == task.PipelineStageId) is not { } stage || task.PageId is null) return ids;
        var siblings = RequiredReviewSiblings(stage, stages).Select(s => s.Id).ToHashSet();
        ids.AddRange(chapterTasks.Where(t => siblings.Contains(t.PipelineStageId) && t.PageId == task.PageId &&
                                             t.Status != StageTaskStatus.Cancelled).Select(t => t.Id));
        return ids;
    }

    /// <summary>Số phiếu sửa còn mở (Editor mở lại phiếu chưa đạt, hoặc ô nhận chưa nộp lại): còn thì chưa duyệt được.</summary>
    public static Task<int> OpenChangeRequestCountAsync(IPanelForgeDbContext db, IReadOnlyCollection<Guid> taskIds, CancellationToken ct) =>
        db.ChangeRequests.CountAsync(c => c.StageTaskId != null && taskIds.Contains(c.StageTaskId.Value) &&
                                          c.Status == ChangeRequestStatus.Open, ct);

    /// <summary>REV-02: duyệt là người duyệt xác minh mọi phiếu sửa đã sửa trong phạm vi duyệt (Resolved → Verified).</summary>
    public static async Task VerifyResolvedChangeRequestsAsync(
        IPanelForgeDbContext db, IReadOnlyCollection<Guid> taskIds, Guid userId, CancellationToken ct)
    {
        var resolved = await db.ChangeRequests.Where(c => c.StageTaskId != null && taskIds.Contains(c.StageTaskId.Value) &&
                                                          c.Status == ChangeRequestStatus.Resolved).ToListAsync(ct);
        foreach (var cr in resolved) cr.Verify(userId);
    }

    /// <summary>
    /// BR-27 (chốt 2026-12-03): người duyệt gửi kèm lần nộp đang xem; Artist đã nộp bản mới thì lần đó đã Superseded,
    /// duyệt nó là duyệt nhầm bản cũ → lý do để trả 409. Không gửi (client cũ) thì bỏ qua.
    /// </summary>
    public static string? StaleSubmissionReason(StageTask task, Guid? viewedSubmissionId) =>
        viewedSubmissionId is { } viewed && viewed != task.CurrentSubmissionId ? StaleSubmissionMessage : null;

    public const string StaleSubmissionMessage =
        "Bản bạn đang xem đã có bản mới hơn. Tải lại màn duyệt để duyệt bản mới nhất.";

    public static Task<StageTaskSubmission?> PendingSubmissionAsync(IPanelForgeDbContext db, StageTask task, CancellationToken ct) =>
        task.CurrentSubmissionId is { } id
            ? db.StageTaskSubmissions.FirstOrDefaultAsync(s => s.Id == id && s.Status == SubmissionStatus.Pending, ct)
            : Task.FromResult<StageTaskSubmission?>(null);

    public static async Task RefreshLotsAsync(IPanelForgeDbContext db, IEnumerable<Guid?> lotIds, IReadOnlyList<StageTask> changed, CancellationToken ct)
    {
        var ids = lotIds.OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0) return;

        var lots = await db.StageTaskLots.Where(l => ids.Contains(l.Id)).ToListAsync(ct);
        var stored = await db.StageTasks.AsNoTracking()
            .Where(t => t.LotId != null && ids.Contains(t.LotId.Value)).ToListAsync(ct);
        var changedById = changed.ToDictionary(t => t.Id);

        foreach (var lot in lots)
        {
            // Trạng thái mới nhất: bản vừa đổi trong bộ nhớ thắng bản đọc từ DB
            var statuses = stored.Where(t => t.LotId == lot.Id && !changedById.ContainsKey(t.Id))
                .Concat(changed.Where(t => t.LotId == lot.Id))
                .Select(t => t.Status)
                .ToList();
            lot.RefreshStatus(statuses);
        }
    }
}

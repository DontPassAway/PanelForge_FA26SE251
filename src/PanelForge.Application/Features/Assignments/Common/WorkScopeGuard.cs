using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Assignments.Common;

/// <summary>
/// Quyền ghi canvas / bố cục Panel của Artist/Letterer theo ô lưới (cùng luật với tải artwork). Trang có ô đang mở của vai trò
/// người sửa thì chỉ người giữ ô, ở trạng thái đang làm, mới ghi được; đã nộp chờ duyệt thì không ai ghi. Chương chưa có lưới
/// (trước Gate 1) thì theo vai trò Workspace. Vai trò khác (Producer, Writer, Editor) không theo ô nhưng cũng không sửa được
/// trang đã duyệt (BC-03): phải mở lại trang trước để bản sửa quay về luồng duyệt.
/// Tham số panelId giữ cho nơi gọi: ô lưới là cấp Trang nên ghi khung hay cả trang đều xét theo trang.
/// </summary>
/// <param name="Code">Forbidden (ngoài phạm vi việc được giao → 403) hoặc Conflict (trang đã duyệt, cần mở lại → 409).</param>
internal sealed record WorkScopeDenial(string Message, string Code);

internal static class WorkScopeGuard
{
    public const string ApprovedPageMessage =
        "Trang này đã được duyệt nên không sửa trực tiếp được. Hãy mở lại trang (Producer hoặc Editor) rồi sửa, bản sửa sẽ quay về luồng duyệt.";

    private static readonly StageTaskStatus[] GridWorking = [StageTaskStatus.InProgress, StageTaskStatus.ReworkRequired];

    private static readonly StageTaskStatus[] GridOpen =
        [StageTaskStatus.Assigned, StageTaskStatus.InProgress, StageTaskStatus.Submitted, StageTaskStatus.UnderReview, StageTaskStatus.ReworkRequired];

    /// <summary>Lý do và mã lỗi khi chặn, hoặc null nếu được ghi.</summary>
    public static async Task<WorkScopeDenial?> DenyAsync(
        IPanelForgeDbContext db, Guid userId, Guid pageId, Guid? panelId, CancellationToken ct, bool layout = false)
    {
        var chapterId = await db.Pages.AsNoTracking().Where(p => p.Id == pageId).Select(p => (Guid?)p.ChapterId).FirstOrDefaultAsync(ct);
        if (chapterId is null) return null; // handler tự báo không tồn tại

        if (await AwaitingReviewAsync(db, chapterId.Value, pageId, ct) is { } pending) return pending;

        var seriesId = await db.Chapters.AsNoTracking().Where(c => c.Id == chapterId).Select(c => (Guid?)c.SeriesId).FirstOrDefaultAsync(ct);
        if (seriesId is null) return null;
        var series = await db.Series.AsNoTracking().Where(s => s.Id == seriesId)
            .Select(s => new { s.WorkspaceId, s.AiImageLevel }).FirstOrDefaultAsync(ct);
        var workspaceId = series?.WorkspaceId ?? Guid.Empty;
        // Plan 19 §6, chỉ còn cho chương AI cũ chưa có lưới: đã nộp thì khoá cả lớp chữ tới khi Editor bấm "Chỉnh sửa".
        // Chương có lưới chỉ theo luật lưới, kể cả khi còn dòng nộp từ luồng cũ.
        if (series is { AiImageLevel: not AiImageLevel.Off }
            && !await UsesGridAsync(db, chapterId.Value, ct)
            && (await AiChapterSubmissionRules.EvaluateAsync(db, chapterId.Value, ct)).State != AiChapterSubmissionState.Editing)
            return new WorkScopeDenial(AiChapterSubmissionRules.SubmittedMessage, ResultErrorCodes.AiChapterSubmitted);
        // BC-03: trang đã duyệt thì không ai sửa thẳng, kể cả người từng giữ ô; trả 409 để giao diện chỉ lối mở lại trang
        if (await IsPageApprovedAsync(db, chapterId.Value, pageId, ct))
            return new WorkScopeDenial(ApprovedPageMessage, ResultErrorCodes.PageApproved);
        // Plan 41: một người có thể giữ cả Vẽ và Chữ; ghi được khi một trong các việc sản xuất của họ cho phép.
        string? denied = null;
        foreach (var r in new[] { WorkspaceRole.Artist, WorkspaceRole.Letterer })
        {
            if (!await SeriesCapabilities.HasRoleAsync(db, workspaceId, seriesId.Value, userId, r, ct)) continue;
            // Lưới V3: trang có ô đang mở (đã giao, chưa duyệt) của vai trò này thì chỉ người giữ ô, ở trạng thái làm việc và đầu vào
            // còn hiệu lực, mới ghi được. Ô lưới là cấp Trang nên ghi panel hay cả trang đều xét theo trang.
            var grid = await GridDenyReasonAsync(db, userId, r, chapterId.Value, pageId, layout, ct);
            if (string.IsNullOrEmpty(grid)) return null;
            denied ??= grid;
        }
        return denied is null ? null : new WorkScopeDenial(denied, ResultErrorCodes.Forbidden);
    }

    public static async Task<WorkScopeDenial?> AwaitingReviewAsync(IPanelForgeDbContext db, Guid chapterId, Guid pageId, CancellationToken ct)
    {
        await db.LockChapterAsync(chapterId, ct);
        var pending = await PageReviewLock.Pending(db).AnyAsync(t => t.ChapterId == chapterId && (t.PageId == pageId || t.PageId == null), ct);
        return pending ? new WorkScopeDenial(PageReviewLock.Message, ResultErrorCodes.PageAwaitingReview) : null;
    }

    /// <summary>
    /// Trang đã duyệt = mọi ô cấp Trang chưa huỷ của trang đều Approved. Mở lại một ô (ReworkRequired) là trang hết "đã duyệt".
    /// Chương chưa dùng lưới thì không có trạng thái duyệt trang.
    /// </summary>
    public static async Task<bool> IsPageApprovedAsync(IPanelForgeDbContext db, Guid chapterId, Guid pageId, CancellationToken ct)
    {
        var statuses = await db.StageTasks.AsNoTracking()
            .Where(t => t.ChapterId == chapterId && t.PageId == pageId && t.Status != StageTaskStatus.Cancelled)
            .Select(t => t.Status).ToListAsync(ct);
        return statuses.Count > 0 && statuses.All(s => s == StageTaskStatus.Approved);
    }

    /// <summary>Chương đã sinh ô lưới (ô chưa huỷ, kể cả chưa giao lô) thì luật lưới thay cho luật V2.</summary>
    public static Task<bool> UsesGridAsync(IPanelForgeDbContext db, Guid chapterId, CancellationToken ct)
        => db.StageTasks.AsNoTracking().AnyAsync(t => t.ChapterId == chapterId && t.Status != StageTaskStatus.Cancelled, ct);

    /// <summary>null = chương chưa có lưới (theo vai trò Workspace); "" = cho ghi; còn lại = lý do chặn.</summary>
    private static async Task<string?> GridDenyReasonAsync(
        IPanelForgeDbContext db, Guid userId, WorkspaceRole role, Guid chapterId, Guid pageId, bool layout, CancellationToken ct)
    {
        var cells = await (from t in db.StageTasks.AsNoTracking()
                           join l in db.StageTaskLots.AsNoTracking() on t.LotId equals (Guid?)l.Id
                           where t.ChapterId == chapterId && l.AssignedRole == role
                                 && (t.PageId == pageId || t.PageId == null) && GridOpen.Contains(t.Status)
                           select new { t.Status, t.IsInputOutdated, t.PipelineStageId, l.AssigneeUserId }).ToListAsync(ct);
        if (cells.Count == 0)
        {
            // Chương đã dùng lưới (kể cả mới sinh ô, chưa giao lô): không có ô mở của vai trò này trên trang thì từ chối.
            return await UsesGridAsync(db, chapterId, ct)
                ? "Trang này không có ô việc đang mở của bạn trên lưới giao việc (chưa giao hoặc đã duyệt); không sửa được."
                : null;
        }

        var mine = cells.Where(c => c.AssigneeUserId == userId).ToList();
        var working = mine.Where(c => GridWorking.Contains(c.Status) && !c.IsInputOutdated).ToList();
        if (working.Count > 0)
        {
            if (!layout) return "";
            // Bố cục khung do công đoạn vẽ đầu tiên (thường Pencil) chốt; Ink/Color chỉ vẽ lên khung đó.
            var firstArtStage = await (from t in db.StageTasks.AsNoTracking()
                                       join s in db.PipelineStages.AsNoTracking() on t.PipelineStageId equals s.Id
                                       where t.ChapterId == chapterId && t.PageId == pageId && t.Status != StageTaskStatus.Cancelled
                                             && s.AllowedRole == WorkspaceRole.Artist
                                       orderby s.StageOrder
                                       select (Guid?)s.Id).FirstOrDefaultAsync(ct);
            return firstArtStage is null || working.Any(c => c.PipelineStageId == firstArtStage)
                ? ""
                : "Bố cục khung do công đoạn vẽ đầu tiên chốt; công đoạn này chỉ vẽ lên khung. Muốn đổi khung cần Producer mở lại ô đó.";
        }
        if (mine.Count == 0) return "Trang này đang giao cho người khác trên lưới giao việc; bạn không có quyền sửa.";
        if (mine.Any(c => c.IsInputOutdated)) return "Đầu vào của ô việc đã lỗi thời, chờ Producer xử lý Impact Review trước khi sửa tiếp.";
        if (mine.Any(c => c.Status == StageTaskStatus.Assigned)) return "Ô việc chưa bắt đầu: bấm Bắt đầu khi công đoạn trước đã được duyệt.";
        return "Phần này đang chờ duyệt; không sửa được nội dung đã nộp.";
    }
}

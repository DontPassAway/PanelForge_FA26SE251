using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Common;

/// <summary>Một điều kiện của cổng duyệt/khoá chương. Blocking = ApproveChapter sẽ từ chối; còn lại chỉ là cảnh báo.</summary>
public sealed record ChapterLockGateItem(string Code, bool Blocking, int Count, string Message);

public sealed record ChapterLockGateDto(Guid ChapterId, ChapterStatus Status, bool CanApprove, IReadOnlyList<ChapterLockGateItem> Items);

/// <summary>
/// Cổng tất định trước khi duyệt/khoá chương (BR-12, CF3 Consistency gate) — KHÔNG dùng LLM.
/// MỘT nguồn luật cho ApproveChapterCommand (chặn thật) và GetChapterLockGateQuery (liệt kê cho Producer), nên hai nơi không lệch nhau.
/// </summary>
public static class ChapterLockGate
{
    public static async Task<List<ChapterLockGateItem>> EvaluateAsync(IPanelForgeDbContext db, Chapter chapter, CancellationToken ct)
    {
        var items = new List<ChapterLockGateItem>();
        void Block(string code, int count, string message) { if (count > 0) items.Add(new(code, true, count, message)); }
        void Warn(string code, int count, string message) { if (count > 0) items.Add(new(code, false, count, message)); }

        var pageCount = await db.Pages.CountAsync(p => p.ChapterId == chapter.Id, ct);
        if (pageCount == 0)
            items.Add(new("NO_PAGES", true, 0, "Chapter chưa có Page nào, chưa thể duyệt."));
        // PG-4: cảnh báo mềm khi số trang lệch quá ±20% mục tiêu, không chặn duyệt
        else if (chapter.PageCountWarning(pageCount) is { } pageCountWarning)
            items.Add(new("PAGE_COUNT_OFF_TARGET", false, pageCount, pageCountWarning));

        // Lưới V3: chương đã sinh ô (kể cả chưa giao lô) là chương dùng lưới; ô Unassigned cũng chặn duyệt chương.
        var usesGrid = await WorkScopeGuard.UsesGridAsync(db, chapter.Id, ct);
        var gridUnfinished = usesGrid
            ? await db.StageTasks.CountAsync(t => t.ChapterId == chapter.Id &&
                t.Status != StageTaskStatus.Approved && t.Status != StageTaskStatus.Cancelled, ct)
            : 0;
        Block("TASK_GRID_NOT_APPROVED", gridUnfinished, $"Còn {gridUnfinished} ô trên lưới giao việc chưa được duyệt, chưa thể duyệt Chapter.");

        var openRequests = await db.ChangeRequests.CountAsync(c => c.ChapterId == chapter.Id &&
            (c.Status == ChangeRequestStatus.Open || c.Status == ChangeRequestStatus.Resolved), ct);
        Block("OPEN_CHANGE_REQUESTS", openRequests, $"Còn {openRequests} yêu cầu sửa chưa đóng, chưa thể duyệt Chapter.");

        var blockingFindings = await db.ConsistencyFindings.Where(ConsistencyFinding.OpenFilter).CountAsync(f => f.ChapterId == chapter.Id &&
            f.Severity == ConsistencyFindingSeverity.Blocking &&
            // Finding ảnh kiểu cũ dùng điểm giả (hash) → không được chặn duyệt chương
            f.RuleCode != PanelForge.Application.Features.Consistency.Common.ConsistencyChecker.VisualCharacterDeviation, ct);
        Block("BLOCKING_FINDINGS", blockingFindings, $"Còn {blockingFindings} lỗi nhất quán mức Blocking chưa xử lý, chưa thể duyệt Chapter.");

        // BR-12: cờ ảnh hưởng ⚑ chưa quyết định Keep/Rework. Ô đã duyệt vẫn có thể mang cờ nên TASK_GRID_NOT_APPROVED không bắt được.
        var impactFlags =
            await db.StageTasks.CountAsync(t => t.ChapterId == chapter.Id && t.IsInputOutdated && t.Status != StageTaskStatus.Cancelled, ct);
        Block("IMPACT_FLAGS", impactFlags, $"Còn {impactFlags} cờ ảnh hưởng ⚑ chưa quyết định Keep/Rework, chưa thể duyệt Chapter.");

        // Q45 (Plan 19 §2.6): chương AI cũ chưa có lưới thì cổng là Producer duyệt ảnh AI từng trang. Chương mới luôn có lưới.
        var aiSeries = await db.Series.AsNoTracking().Where(s => s.Id == chapter.SeriesId)
            .Select(s => s.AiImageLevel).FirstOrDefaultAsync(ct) == AiImageLevel.DraftPerStep;
        if (aiSeries && !usesGrid)
        {
            // Plan 19 §6: Editor rút chương về chỉnh sửa thì Producer chưa duyệt chương được, kể cả khi mọi trang còn "Đã duyệt"
            var submission = await AiChapterSubmissionRules.EvaluateAsync(db, chapter.Id, ct);
            Block("AI_CHAPTER_NOT_SUBMITTED", submission.State == AiChapterSubmissionState.Editing ? 1 : 0,
                "Chương chưa có lưới việc, chưa thể duyệt Chapter. Producer tạo lưới việc rồi giao việc cho Artist và Letterer.");
            var aiPages = await AiPageReviewRules.EvaluateAsync(db, chapter.SeriesId, chapter.Id, ct);
            var notApproved = aiPages.Where(p => p.State != AiPageState.Approved).Select(p => p.PageNumber).ToList();
            Block("AI_PAGES_NOT_APPROVED", notApproved.Count,
                $"Trang {string.Join(", ", notApproved)} chưa được Producer duyệt ảnh AI, chưa thể duyệt Chapter.");
        }
        else
        {
            // Trang chưa từng được giao cho Artist/Letterer thì không có lượt duyệt Gate 2 nào. Đang để cảnh báo vì luồng cũ
            // vẫn cho phép duyệt chương không qua giao việc; chuyển thành Block khi Gate 1 tự giao Page (P1-02).
            var unassignedPages = await PagesWithoutProductionWorkAsync(db, chapter.Id, ct);
            if (unassignedPages.Count > 0)
                items.Add(new("PAGES_WITHOUT_WORK", false, unassignedPages.Count,
                    $"Trang {string.Join(", ", unassignedPages)} chưa được giao cho Artist/Letterer nên chưa được duyệt trang."));
        }

        // Cảnh báo (không chặn Approve): script chưa đóng băng, đề xuất AI còn chờ quyết định (sẽ không Accept được sau khi duyệt)
        if (!chapter.IsScriptFrozen) items.Add(new("SCRIPT_NOT_FROZEN", false, 0, "Kịch bản chưa được đóng băng (freeze-script)."));
        var pendingAi = await db.AiSuggestions.CountAsync(s => s.ChapterId == chapter.Id && s.Status == AiSuggestionStatus.Pending, ct);
        Warn("PENDING_AI_SUGGESTIONS", pendingAi, $"Còn {pendingAi} đề xuất AI chờ quyết định; sau khi duyệt sẽ không Accept được nữa.");

        return items;
    }

    private static async Task<List<int>> PagesWithoutProductionWorkAsync(IPanelForgeDbContext db, Guid chapterId, CancellationToken ct)
    {
        // Ô cấp Trang đã giao (theo lô) cho Artist/Letterer là trang đã có việc.
        var covered = await (from t in db.StageTasks.AsNoTracking()
                             join l in db.StageTaskLots.AsNoTracking() on t.LotId equals (Guid?)l.Id
                             where t.ChapterId == chapterId && t.PageId != null && t.Status != StageTaskStatus.Cancelled &&
                                   (l.AssignedRole == WorkspaceRole.Artist || l.AssignedRole == WorkspaceRole.Letterer)
                             select t.PageId!.Value).Distinct().ToListAsync(ct);

        return await db.Pages.AsNoTracking()
            .Where(p => p.ChapterId == chapterId && !covered.Contains(p.Id))
            .OrderBy(p => p.PageNumber).Select(p => p.PageNumber)
            .ToListAsync(ct);
    }
}

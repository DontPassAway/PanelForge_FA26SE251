using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Common;

/// <summary>Trạng thái nộp của chương ảnh AI (Plan 19 §6, quyết định 2026-12-06).</summary>
public enum AiChapterSubmissionState
{
    /// <summary>Editor đang làm (chưa nộp, hoặc đã bấm "Chỉnh sửa").</summary>
    Editing,
    /// <summary>Đã nộp, Producer đang xem; ảnh bị khoá, Editor bấm "Chỉnh sửa" để sửa tiếp.</summary>
    Submitted,
    /// <summary>Producer trả sửa ít nhất một trang sau lần nộp; Editor sửa rồi nộp lại.</summary>
    Returned
}

public sealed record AiChapterSubmissionInfo(AiChapterSubmissionState State, Guid? SubmittedByUserId, DateTime? SubmittedAt);

/// <summary>
/// Luồng nộp chương ảnh AI: Editor nộp cả chương → Producer duyệt / trả từng trang → "Duyệt cả chương". Tính từ dòng
/// <c>ai_chapter_submissions</c> mới nhất và các quyết định trả sửa sau lần nộp đó (chỉ thêm, không sửa dòng cũ).
/// </summary>
public static class AiChapterSubmissionRules
{
    public const string SubmittedMessage = "Chương đang chờ Producer duyệt nên ảnh bị khoá. Bấm \"Chỉnh sửa\" để sửa tiếp.";

    public static async Task<Dictionary<Guid, AiChapterSubmissionInfo>> EvaluateAsync(IPanelForgeDbContext db,
        IReadOnlyCollection<Guid> chapterIds, CancellationToken ct)
    {
        var latest = (await db.AiChapterSubmissions.AsNoTracking().Where(s => chapterIds.Contains(s.ChapterId))
                .Select(s => new { s.ChapterId, s.Action, s.UserId, s.CreatedAt }).ToListAsync(ct))
            .GroupBy(s => s.ChapterId).ToDictionary(g => g.Key, g => g.MaxBy(s => s.CreatedAt)!);
        // Quyết định mới nhất của từng trang: trang bị trả rồi Producer đổi ý duyệt thì chương không còn "bị trả"
        var latestByPage = (await db.AiPageReviews.AsNoTracking().Where(r => chapterIds.Contains(r.ChapterId))
                .Select(r => new { r.ChapterId, r.PageId, r.Decision, r.CreatedAt }).ToListAsync(ct))
            .GroupBy(r => r.PageId).Select(g => g.MaxBy(r => r.CreatedAt)!).ToList();

        var result = new Dictionary<Guid, AiChapterSubmissionInfo>();
        foreach (var id in chapterIds)
        {
            if (!latest.TryGetValue(id, out var s) || s.Action != AiChapterSubmissionAction.Submitted)
            {
                result[id] = new AiChapterSubmissionInfo(AiChapterSubmissionState.Editing, null, null);
                continue;
            }
            // Ảnh và chữ khoá khi đã nộp, nên quyết định trả sau lần nộp vẫn còn hiệu lực tới khi Editor rút về
            var returned = latestByPage.Any(r => r.ChapterId == id && r.CreatedAt >= s.CreatedAt
                && r.Decision == AiPageReviewDecision.ChangesRequested);
            result[id] = new AiChapterSubmissionInfo(
                returned ? AiChapterSubmissionState.Returned : AiChapterSubmissionState.Submitted, s.UserId, s.CreatedAt);
        }
        return result;
    }

    public static async Task<AiChapterSubmissionInfo> EvaluateAsync(IPanelForgeDbContext db, Guid chapterId, CancellationToken ct) =>
        (await EvaluateAsync(db, [chapterId], ct))[chapterId];

    /// <summary>Producer của Studio nhận thông báo nộp chương / tự khoá Canon.</summary>
    public static async Task NotifyProducersAsync(IPanelForgeDbContext db, Guid workspaceId, NotificationType type, string title,
        string message, Guid? seriesId, Guid? chapterId, CancellationToken ct, Guid? bibleEntryId = null)
    {
        var producers = await db.WorkspaceMembers.AsNoTracking().Where(m => m.WorkspaceId == workspaceId
            && m.Role == WorkspaceRole.Producer && m.Status == WorkspaceMemberStatus.Active).Select(m => m.UserId).ToListAsync(ct);
        var owner = await db.StudioWorkspaces.AsNoTracking().Where(w => w.Id == workspaceId).Select(w => w.OwnerId).FirstOrDefaultAsync(ct);
        if (owner != Guid.Empty) producers.Add(owner);
        foreach (var userId in producers.Distinct())
            db.Notifications.Add(Notification.Create(userId, type, title, message, chapterId: chapterId, seriesId: seriesId,
                bibleEntryId: bibleEntryId));
    }
}

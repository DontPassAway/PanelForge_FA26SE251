using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Common;

/// <summary>Trạng thái ảnh AI của một trang trên Series bật AI (Q45 / Plan 19 §2.6).</summary>
public enum AiPageState
{
    /// <summary>Chưa panel nào có ảnh chốt.</summary>
    Empty,
    /// <summary>Còn panel chưa có ảnh chốt hoặc còn nháp đang sinh.</summary>
    InProgress,
    /// <summary>Mọi panel đã có ảnh chốt, chờ Producer duyệt (chưa duyệt hoặc Editor đã đổi ảnh sau lần quyết định trước).</summary>
    AwaitingReview,
    /// <summary>Producer trả sửa, Editor chưa chốt lại ảnh nào sau đó.</summary>
    ChangesRequested,
    /// <summary>Producer duyệt, Editor chưa đổi ảnh nào sau đó.</summary>
    Approved
}

public sealed record AiPageReviewInfo(AiPageReviewDecision Decision, string? Note, Guid ReviewedByUserId, DateTime CreatedAt);

public sealed record AiPageStatus(
    Guid ChapterId, Guid PageId, int PageNumber, int PanelsTotal, int PanelsChosen, int Running, DateTime? LastChosenAt,
    AiPageReviewInfo? LatestReview, AiPageState State, IReadOnlySet<Guid> ImageContributorIds);

/// <summary>
/// Một nguồn luật cho hàng chờ duyệt ảnh AI của Producer, cổng duyệt chương (ChapterLockGate) và bảng tiến độ Series.
/// Panel "có ảnh chốt" = có nháp ở trạng thái Used. Quyết định chỉ còn hiệu lực khi không có ảnh nào được chốt sau nó.
/// </summary>
public static class AiPageReviewRules
{
    public static async Task<List<AiPageStatus>> EvaluateAsync(IPanelForgeDbContext db, Guid seriesId, Guid? chapterId, CancellationToken ct)
    {
        var chapterIds = await db.Chapters.AsNoTracking()
            .Where(c => c.SeriesId == seriesId && (chapterId == null || c.Id == chapterId))
            .Select(c => c.Id).ToListAsync(ct);
        var pages = await db.Pages.AsNoTracking().Where(p => chapterIds.Contains(p.ChapterId))
            .Select(p => new { p.Id, p.ChapterId, p.PageNumber }).ToListAsync(ct);
        var pageIds = pages.Select(p => p.Id).ToList();
        var panelCounts = await db.Panels.AsNoTracking().Where(p => pageIds.Contains(p.PageId))
            .GroupBy(p => p.PageId).Select(g => new { PageId = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.PageId, g => g.Count, ct);
        var drafts = await db.AiImageDrafts.AsNoTracking()
            .Where(d => d.Kind == AiImageDraftKind.Panel && d.SeriesId == seriesId && d.ChapterId != null
                && chapterIds.Contains(d.ChapterId.Value) && (d.Status == AiImageDraftStatus.Used
                || d.Status == AiImageDraftStatus.Queued || d.Status == AiImageDraftStatus.Running))
            .Select(d => new { d.PageId, d.PanelId, d.Status, d.RequestedByUserId, d.DecidedByUserId, d.DecidedAt })
            .ToListAsync(ct);
        var reviews = await db.AiPageReviews.AsNoTracking().Where(r => chapterIds.Contains(r.ChapterId))
            .Select(r => new { r.PageId, r.Decision, r.Note, r.ReviewedByUserId, r.CreatedAt }).ToListAsync(ct);
        var latestReview = reviews.GroupBy(r => r.PageId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.CreatedAt).First());
        // Lớp chữ (Plan 19 §6.4): phiên bản trang ở mỗi lần nộp; trang đổi phiên bản giữa lần nộp trước quyết định và lần nộp mới nhất
        // là trang Editor đã sửa chữ sau quyết định đó → quyết định hết hiệu lực
        var submits = (await db.AiChapterSubmissions.AsNoTracking()
                .Where(x => chapterIds.Contains(x.ChapterId) && x.Action == AiChapterSubmissionAction.Submitted && x.PageVersionsJson != null)
                .Select(x => new { x.ChapterId, x.CreatedAt, x.PageVersionsJson }).ToListAsync(ct))
            .Select(x => (x.ChapterId, x.CreatedAt, Versions: ParseVersions(x.PageVersionsJson)))
            .OrderBy(x => x.CreatedAt).ToList();
        bool TextChangedSince(Guid chapterId, Guid pageId, DateTime reviewedAt)
        {
            var mine = submits.Where(x => x.ChapterId == chapterId).ToList();
            if (mine.Count == 0) return false;
            var atReview = mine.LastOrDefault(x => x.CreatedAt <= reviewedAt);
            return atReview.Versions is { } before && before.TryGetValue(pageId, out var v0)
                && mine[^1].Versions.TryGetValue(pageId, out var v1) && v0 != v1;
        }

        var result = new List<AiPageStatus>(pages.Count);
        foreach (var page in pages.OrderBy(p => p.PageNumber))
        {
            var mine = drafts.Where(d => d.PageId == page.Id).ToList();
            var used = mine.Where(d => d.Status == AiImageDraftStatus.Used).ToList();
            // Ảnh chính hiện hành của panel = lần chốt mới nhất
            var current = used.GroupBy(d => d.PanelId).Select(g => g.OrderByDescending(d => d.DecidedAt).First()).ToList();
            var running = mine.Count(d => d.Status != AiImageDraftStatus.Used);
            var total = panelCounts.GetValueOrDefault(page.Id);
            var lastChosenAt = used.Max(d => d.DecidedAt);
            var review = latestReview.TryGetValue(page.Id, out var r)
                ? new AiPageReviewInfo(r.Decision, r.Note, r.ReviewedByUserId, r.CreatedAt) : null;
            var reviewStillValid = review is not null && (lastChosenAt is null || review.CreatedAt >= lastChosenAt)
                && !TextChangedSince(page.ChapterId, page.Id, review.CreatedAt);
            var complete = total > 0 && current.Count >= total && running == 0;

            var state = current.Count == 0 && review is null ? AiPageState.Empty
                : reviewStillValid && review!.Decision == AiPageReviewDecision.ChangesRequested ? AiPageState.ChangesRequested
                : !complete ? AiPageState.InProgress
                : reviewStillValid && review!.Decision == AiPageReviewDecision.Approved ? AiPageState.Approved
                : AiPageState.AwaitingReview;
            var contributors = current.SelectMany(d => new[] { d.RequestedByUserId, d.DecidedByUserId ?? d.RequestedByUserId }).ToHashSet();
            result.Add(new AiPageStatus(page.ChapterId, page.Id, page.PageNumber, total, current.Count, running, lastChosenAt, review,
                state, contributors));
        }
        return result;
    }

    private static Dictionary<Guid, long> ParseVersions(string? json) =>
        string.IsNullOrEmpty(json) ? [] : System.Text.Json.JsonSerializer.Deserialize<Dictionary<Guid, long>>(json) ?? [];
}

using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Common;

/// <summary>
/// Quyết định 2026-12-06 (Plan 19 §6.7): ở series dùng AI, Editor dịch các ngôn ngữ Producer đã mở ngay trên bàn dịch, trước khi nộp
/// chương. Nộp chương = nộp mọi trang bản dịch còn lại; Producer duyệt trang AI = duyệt luôn bản dịch của trang đó (thay bước Editor
/// thẩm định của luồng Letterer, BR-06 vẫn giữ vì Producer không dịch). Rút về "Chỉnh sửa" = rút các trang dịch đang chờ duyệt.
/// </summary>
public static class AiTranslationRules
{
    /// <summary>Ấn bản dịch Producer đã mở của chương mà luồng AI còn phải xử lý.</summary>
    public static Task<List<ChapterEdition>> OpenedEditionsAsync(IPanelForgeDbContext db, Guid chapterId, CancellationToken ct) =>
        db.ChapterEditions
            .Where(e => e.ChapterId == chapterId && e.OpenedAt != null
                && (e.Status == EditionStatus.Draft || e.Status == EditionStatus.InReview || e.Status == EditionStatus.EditorApproved))
            .OrderBy(e => e.LanguageCode)
            .ToListAsync(ct);

    /// <summary>
    /// Nộp mọi trang bản dịch chưa nộp của các ấn bản đã mở. Trang do người khác dịch phải được người đó nộp trước.
    /// Trả về lý do chặn, hoặc null khi đã nộp đủ (chưa lưu).
    /// </summary>
    public static async Task<string?> SubmitAsync(
        IPanelForgeDbContext db, IPageRepository pages, Guid chapterId, Guid userId, CancellationToken ct)
    {
        var editions = await OpenedEditionsAsync(db, chapterId, ct);
        if (editions.Count == 0) return null;

        var chapter = await db.Chapters.Include(c => c.Series).FirstAsync(c => c.Id == chapterId, ct);
        var chapterPages = await db.Pages.Where(p => p.ChapterId == chapterId && !p.IsDeleted)
            .OrderBy(p => p.PageNumber).ToListAsync(ct);
        var dialoguePages = await EditionWorkGuard.PagesWithScriptDialogueAsync(db, chapterId, ct);

        foreach (var edition in editions.Where(e => e.Status != EditionStatus.EditorApproved))
        {
            var lang = edition.LanguageCode.ToUpperInvariant();
            var reviews = await db.PageTranslationReviews.Where(r => r.EditionId == edition.Id)
                .ToDictionaryAsync(r => r.PageId, ct);
            var translators = await EditionWorkGuard.PageTranslatorsAsync(db, edition, chapterPages.Select(p => p.Id).ToList(), ct);
            foreach (var page in chapterPages)
            {
                if (reviews.TryGetValue(page.Id, out var review)
                    && review.Status is PageTranslationStatus.Submitted or PageTranslationStatus.Approved)
                    continue;
                if (translators[page.Id] != userId)
                    return $"Bản {lang} trang {page.PageNumber} chưa được người dịch nộp.";
                var submitted = await EditionWorkGuard.SubmitPageCoreAsync(db, pages, chapter, edition, page, userId, dialoguePages, ct);
                if (!submitted.IsSuccess)
                    return $"Bản dịch {lang}: {submitted.ErrorMessage}";
            }
        }
        return null;
    }

    /// <summary>
    /// Producer duyệt trang AI: các trang dịch đang chờ của những trang này chuyển Approved; ấn bản đủ trang duyệt thì sang
    /// EditorApproved để Producer nghiệm thu như luồng thường (chưa lưu).
    /// </summary>
    public static async Task ApprovePagesAsync(
        IPanelForgeDbContext db, Guid chapterId, IReadOnlyCollection<Guid> pageIds, Guid reviewerUserId, CancellationToken ct)
    {
        var editions = await OpenedEditionsAsync(db, chapterId, ct);
        if (editions.Count == 0) return;
        var chapterPageIds = await db.Pages.Where(p => p.ChapterId == chapterId && !p.IsDeleted).Select(p => p.Id).ToListAsync(ct);

        foreach (var edition in editions.Where(e => e.Status == EditionStatus.InReview))
        {
            var reviews = await db.PageTranslationReviews.Where(r => r.EditionId == edition.Id).ToListAsync(ct);
            foreach (var review in reviews.Where(r => pageIds.Contains(r.PageId) && r.Status == PageTranslationStatus.Submitted))
                review.Review(PageTranslationStatus.Approved, reviewerUserId);
            if (chapterPageIds.All(id => reviews.Any(r => r.PageId == id && r.Status == PageTranslationStatus.Approved)))
                edition.ReviewApprove();
        }
    }

    /// <summary>Editor bấm "Chỉnh sửa": rút các trang dịch đang chờ duyệt về để sửa; ấn bản không còn trang chờ thì về Draft (chưa lưu).</summary>
    public static async Task RecallAsync(IPanelForgeDbContext db, Guid chapterId, Guid userId, CancellationToken ct)
    {
        foreach (var edition in await OpenedEditionsAsync(db, chapterId, ct))
        {
            var submitted = await db.PageTranslationReviews
                .Where(r => r.EditionId == edition.Id && r.Status == PageTranslationStatus.Submitted).ToListAsync(ct);
            foreach (var review in submitted)
                review.Recall(userId);
            if (submitted.Count > 0 && edition.Status == EditionStatus.InReview)
                edition.RecallToDraft();
        }
    }
}

using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Common;

/// <summary>
/// TASK-10.6 AC #5: Helper dùng chung để vô hiệu Approved/Submitted của trang và hạ ấn bản EditorApproved về InReview
/// khi bóng gốc bị sửa/xoá/thêm mới hoặc kịch bản thay đổi.
/// </summary>
internal static class EditionSourceInvalidation
{
    public static async Task InvalidatePageAsync(
        IPanelForgeDbContext db,
        Guid pageId,
        string reason,
        CancellationToken ct)
    {
        await InvalidatePagesAsync(db, [pageId], reason, ct);
    }

    public static async Task InvalidatePagesAsync(
        IPanelForgeDbContext db,
        IEnumerable<Guid> pageIds,
        string reason,
        CancellationToken ct)
    {
        var pageIdList = pageIds.Distinct().ToList();
        if (pageIdList.Count == 0) return;

        var reviews = await db.PageTranslationReviews
            .Where(r => pageIdList.Contains(r.PageId) && (r.Status == PageTranslationStatus.Approved || r.Status == PageTranslationStatus.Submitted))
            .ToListAsync(ct);

        if (reviews.Count == 0) return;

        foreach (var r in reviews)
        {
            r.InvalidateApproved(reason);
        }

        var edIds = reviews.Select(r => r.EditionId).Distinct().ToList();
        var eds = await db.ChapterEditions
            .Where(e => edIds.Contains(e.Id) && e.Status == EditionStatus.EditorApproved)
            .ToListAsync(ct);

        foreach (var ed in eds)
        {
            ed.InvalidateEditorApproval();
        }

        // Không tự SaveChangesAsync ở đây: handler gọi sẽ tự lưu hoặc gọi SaveWithRetryAsync sau khi Marten thành công.
    }

    /// <summary>
    /// Lưu các thay đổi EF sau khi Marten đã lưu thành công.
    /// Nếu gặp xung đột concurrency EF (xmin do request khác cập nhật PageTranslationReview hoặc ChapterEdition),
    /// tải lại các entry và áp lại vô hiệu (retry 1 lần) thay vì gây lỗi 500.
    /// </summary>
    public static async Task SaveWithRetryAsync(
        IPanelForgeDbContext db,
        Guid pageId,
        string reason,
        CancellationToken ct)
    {
        await SavePagesWithRetryAsync(db, [pageId], reason, ct);
    }

    public static async Task SavePagesWithRetryAsync(
        IPanelForgeDbContext db,
        IEnumerable<Guid> pageIds,
        string reason,
        CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            var pageIdList = pageIds.Distinct().ToList();

            // Tải lại các entry bị xung đột
            foreach (var entry in ex.Entries)
            {
                await entry.ReloadAsync(ct);
            }

            // Áp lại luật vô hiệu trên bản mới tải
            var reviews = await db.PageTranslationReviews
                .Where(r => pageIdList.Contains(r.PageId) && (r.Status == PageTranslationStatus.Approved || r.Status == PageTranslationStatus.Submitted))
                .ToListAsync(ct);

            foreach (var r in reviews)
            {
                r.InvalidateApproved(reason);
            }

            var edIds = reviews.Select(r => r.EditionId).Distinct().ToList();
            var eds = await db.ChapterEditions
                .Where(e => edIds.Contains(e.Id) && e.Status == EditionStatus.EditorApproved)
                .ToListAsync(ct);

            foreach (var ed in eds)
            {
                ed.InvalidateEditorApproval();
            }

            await db.SaveChangesAsync(ct);
        }
    }
}

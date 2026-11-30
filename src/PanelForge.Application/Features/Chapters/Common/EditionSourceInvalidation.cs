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

        await db.SaveChangesAsync(ct);
    }
}

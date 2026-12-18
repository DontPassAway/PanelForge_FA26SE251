using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Assignments.Common;

public static class PageReviewLock
{
    public const string Message = "Trang đang chờ duyệt. Trả trang về trước khi sửa.";

    internal static IQueryable<StageTask> Pending(IPanelForgeDbContext db) => db.StageTasks.AsNoTracking()
        .Where(t => t.Status == StageTaskStatus.Submitted || t.Status == StageTaskStatus.UnderReview);

    public static Task<bool> CoversRouteAsync(IPanelForgeDbContext db, Guid? pageId, Guid? panelId, CancellationToken ct)
    {
        var pages = pageId.HasValue ? db.Pages.Where(p => p.Id == pageId)
            : db.Pages.Where(p => db.Panels.Any(panel => panel.Id == panelId && panel.PageId == p.Id));
        return Pending(db).AnyAsync(t => pages.Any(p => p.ChapterId == t.ChapterId && (t.PageId == null || t.PageId == p.Id)), ct);
    }
}

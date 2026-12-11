using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Services;

namespace PanelForge.Application.Features.Panels.Common;

/// <summary>Tính lại thứ tự đọc cả trang theo hướng sản xuất của Series (ART-01). Thứ tự đọc client gửi lên không được dùng.</summary>
public static class PageReadingOrder
{
    public static Task<ReadingDirection> DirectionOfPageAsync(IPanelForgeDbContext db, Guid pageId, CancellationToken ct) =>
        (from p in db.Pages
         join c in db.Chapters on p.ChapterId equals c.Id
         join s in db.Series on c.SeriesId equals s.Id
         where p.Id == pageId
         select s.ReadingDirection).FirstAsync(ct);

    /// <summary>Khung đang lưu của trang cộng <paramref name="added"/> (chưa lưu) được đánh số lại.</summary>
    public static async Task RecomputeAsync(IPanelForgeDbContext db, Guid pageId, CancellationToken ct, Panel? added = null)
    {
        var panels = await db.Panels.Where(p => p.PageId == pageId).ToListAsync(ct);
        if (added is not null) panels.Add(added);
        PanelReadingOrder.Apply(panels, await DirectionOfPageAsync(db, pageId, ct));
    }
}

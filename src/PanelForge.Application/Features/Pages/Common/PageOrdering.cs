using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;

namespace PanelForge.Application.Features.Pages.Common;

/// <summary>
/// Đánh số lại trang trong một Chapter (di chuyển / chèn giữa).
/// </summary>
public static class PageOrdering
{
    // Số tạm cho read model để không đụng unique index (chapter_id, page_number) khi dời nhiều trang
    private const int TempOffset = 1_000_000;

    /// <summary>
    /// Áp số trang mới: append PageReorderedEvent vào Marten cho từng trang đổi số, rồi cập nhật read model EF qua hai bước
    /// (số tạm → số thật). Gọi trong transaction của handler. Trả lỗi nếu một trang không có event stream.
    /// </summary>
    public static async Task<string?> ApplyAsync(
        IPanelForgeDbContext db, IPageRepository repo, Guid chapterId, IReadOnlyDictionary<Guid, int> newNumbers, string? userId, CancellationToken ct)
    {
        var ids = newNumbers.Keys.ToList();
        var rows = await db.Pages.Where(p => p.ChapterId == chapterId && ids.Contains(p.Id)).ToListAsync(ct);
        var changed = rows.Where(r => r.PageNumber != newNumbers[r.Id]).ToList();
        if (changed.Count == 0) return null;

        foreach (var row in changed)
        {
            var aggregate = await repo.GetAsync(row.Id, ct);
            if (aggregate is null) return "Trang này không tồn tại hoặc đã bị xoá.";
            aggregate.Reorder(newNumbers[row.Id]);
            if (userId is not null) aggregate.UpdatedBy = userId;
            await repo.SaveAsync(aggregate, ct);
        }

        foreach (var row in changed) row.Reorder(row.PageNumber + TempOffset);
        await db.SaveChangesAsync(ct);
        foreach (var row in changed)
        {
            row.Reorder(newNumbers[row.Id]);
            if (userId is not null) row.UpdatedBy = userId;
        }
        await db.SaveChangesAsync(ct);
        return null;
    }
}

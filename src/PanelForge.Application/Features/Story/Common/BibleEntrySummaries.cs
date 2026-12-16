using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Story.Common;

/// <summary>
/// Tên, loại và trạng thái Canon của mục Bible cho màn kịch bản liên kết. <c>CanonStatus</c> = CanonLocked nếu có thời kỳ đã khoá,
/// ngược lại trạng thái của thời kỳ mới nhất (Draft khi chưa có thời kỳ).
/// </summary>
public sealed record BibleEntrySummary(Guid Id, string Name, BibleEntryCategory Category, BibleRevisionStatus CanonStatus);

internal static class BibleEntrySummaries
{
    public static async Task<Dictionary<Guid, BibleEntrySummary>> LoadAsync(
        IPanelForgeDbContext db, IReadOnlyCollection<Guid> entryIds, CancellationToken ct)
    {
        if (entryIds.Count == 0) return [];
        var rows = await db.BibleEntries.AsNoTracking()
            .Where(e => entryIds.Contains(e.Id))
            .Select(e => new
            {
                e.Id, e.Name, e.Category,
                Locked = e.Revisions.Any(r => r.ReviewStatus == BibleRevisionStatus.CanonLocked),
                Latest = e.Revisions.OrderByDescending(r => r.VersionNumber).Select(r => (BibleRevisionStatus?)r.ReviewStatus).FirstOrDefault()
            })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.Id, r => new BibleEntrySummary(
            r.Id, r.Name, r.Category, r.Locked ? BibleRevisionStatus.CanonLocked : r.Latest ?? BibleRevisionStatus.Draft));
    }
}

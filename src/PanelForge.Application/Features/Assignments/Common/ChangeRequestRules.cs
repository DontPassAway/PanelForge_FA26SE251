using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Workflow;

namespace PanelForge.Application.Features.Assignments.Common;

/// <summary>Truy vấn dùng chung của ChangeRequest và bài nộp trên lưới (CF3 bước 7–9; BR-06, BR-12).</summary>
internal static class ChangeRequestRules
{
    /// <summary>Tải ChangeRequest thuộc Chapter trên route (chặn IDOR) và bảo đảm Chapter còn InProduction (BR-12).</summary>
    public static async Task<Result<ChangeRequest>> LoadAsync(
        IPanelForgeDbContext db, Guid chapterId, Guid changeRequestId, CancellationToken ct)
    {
        var cr = await db.ChangeRequests.FirstOrDefaultAsync(c => c.Id == changeRequestId && c.ChapterId == chapterId, ct);
        if (cr is null)
            return Result<ChangeRequest>.Failure($"ChangeRequest {changeRequestId} không tồn tại.", ResultErrorCodes.NotFound);

        var chapter = await db.Chapters.AsNoTracking().FirstAsync(c => c.Id == chapterId, ct);
        if (AssignmentRules.ChapterNotEditableReason(chapter) is { } locked)
            return Result<ChangeRequest>.Failure(locked, ResultErrorCodes.Conflict);

        return Result<ChangeRequest>.Success(cr);
    }

    /// <summary>
    /// Bản artwork đang nộp: phiên bản mới nhất của từng (Page, Panel) thuộc các trang việc bao phủ, ở stage của việc
    /// (ảnh cả trang có PanelId null). Ảnh của Panel không còn trong <paramref name="alivePanelIds"/> (đã bị xoá) bị bỏ,
    /// vì nó không còn thuộc bố cục được nộp. Việc cấp Chapter / không có artwork → rỗng.
    /// </summary>
    public static async Task<List<Guid>> LatestArtworkIdsAsync(
        IPanelForgeDbContext db, Guid stageId, IEnumerable<Guid> pageIds, IEnumerable<Guid> alivePanelIds, CancellationToken ct)
    {
        var pages = pageIds.Distinct().ToList();
        if (pages.Count == 0) return [];
        var alive = alivePanelIds.ToHashSet();
        var refs = (await db.AssetReferences.AsNoTracking()
            .Where(r => r.PipelineStageId == stageId && pages.Contains(r.PageId))
            .Select(r => new { r.Id, r.PageId, r.PanelId, r.VersionNumber }).ToListAsync(ct))
            .Where(r => r.PanelId is null || alive.Contains(r.PanelId.Value));
        return refs.GroupBy(r => (r.PageId, r.PanelId))
            .Select(g => g.OrderByDescending(r => r.VersionNumber).First().Id).ToList();
    }
}

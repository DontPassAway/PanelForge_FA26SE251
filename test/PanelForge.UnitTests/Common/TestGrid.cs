using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;

namespace PanelForge.UnitTests.Common;

/// <summary>
/// Gate 3 chỉ mở khi mọi trang đã qua duyệt Gate 2 (BR-12). Test về duyệt / phát hành không quan tâm lưới việc
/// dùng hàm này để trang có sẵn một ô vẽ đã duyệt; người gọi tự SaveChanges.
/// </summary>
public static class TestGrid
{
    public static void AddApprovedCell(PanelForgeDbContext db, Chapter chapter, Page page, Guid producerId, Guid? stageId = null, Guid? artistId = null)
    {
        var stage = stageId ?? Guid.NewGuid();
        var lot = StageTaskLot.Create(chapter.SeriesId, chapter.Id, stage, artistId ?? Guid.NewGuid(), WorkspaceRole.Artist, producerId, null, null);
        var cell = StageTask.Create(chapter.SeriesId, chapter.Id, stage, page.Id);
        cell.AssignTo(lot.Id, prerequisitesApproved: true);
        cell.Start(prerequisitesApproved: true);
        cell.Submit(null, isApprovalGate: false);
        db.AddRange(lot, cell);
    }
}

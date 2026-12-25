using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Application.Features.SeriesMembers.Common;

namespace PanelForge.Application.Features.Assignments.Common;

/// <summary>Luật dùng chung khi giao việc trên lưới và sửa nội dung chương (BR-07, BR-12, ASG-07).</summary>
internal static class AssignmentRules
{
    /// <summary>Số việc chưa xong của một người trong các Series: ô lưới, phiếu sửa, ấn bản và trang dịch, thiết kế Bible (UHC-P8).</summary>
    public static async Task<int> OpenWorkCountAsync(
        IPanelForgeDbContext db, Guid userId, IReadOnlyCollection<Guid> seriesIds, CancellationToken ct) =>
        (await MemberWork.Common.MemberWorkItems.HeldAsync(db, db.Series.Where(s => seriesIds.Contains(s.Id)), userId, ct)).Count;

    /// <summary>
    /// ASG-07 (A10): việc sản xuất chỉ giao sau Gate 1. Chương còn PreProduction (đang viết kịch bản) thì chưa giao được;
    /// Gate 1 tự chuyển chương sang InProduction trước khi tạo lô.
    /// </summary>
    public static string? ProductionNotStartedReason(Chapter chapter) =>
        chapter.Status == ChapterStatus.PreProduction
            ? "Chương chưa qua Gate 1 (Bắt đầu sản xuất), chưa giao việc sản xuất được."
            : null;

    /// <summary>BR-12: Chapter đã Approved/Locked/Published thì không giao hay đổi việc.</summary>
    public static string? ChapterNotEditableReason(Chapter chapter) =>
        chapter.IsContentEditable
            ? null
            : $"Chapter đang ở trạng thái {chapter.Status}, không thể thay đổi việc.";

    private static readonly StageTaskStatus[] NotStarted =
        [StageTaskStatus.Cancelled, StageTaskStatus.Unassigned, StageTaskStatus.Assigned];

    /// <summary>Xoá trang: huỷ các ô chưa bắt đầu của trang (gỡ khỏi lô trước), nếu không trang không bao giờ xoá được.</summary>
    public static async Task CancelUnstartedPageCellsAsync(IPanelForgeDbContext db, Guid pageId, CancellationToken ct)
    {
        var cells = await db.StageTasks
            .Where(t => t.PageId == pageId && (t.Status == StageTaskStatus.Unassigned || t.Status == StageTaskStatus.Assigned))
            .ToListAsync(ct);
        var lotIds = cells.Select(c => c.LotId).ToList();
        foreach (var c in cells)
        {
            if (c.Status == StageTaskStatus.Assigned) c.Unassign();
            c.Cancel();
        }
        await TaskGrid.Common.TaskGridRules.RefreshLotsAsync(db, lotIds, cells, ct);
    }

    /// <summary>Không xoá trang khi đã có ô lưới bắt đầu làm trên đó. Trả lý do chặn, hoặc null nếu xoá được.</summary>
    public static async Task<string?> DeleteBlockedReasonAsync(
        IPanelForgeDbContext db, string what, IReadOnlyCollection<Guid> targetIds, CancellationToken ct)
    {
        // Lưới V3: ô cấp Trang đã bắt đầu (có thành quả) chặn xoá. Ô chưa bắt đầu (Unassigned/Assigned) được huỷ cùng trang
        // ở CancelUnstartedPageCellsAsync. Ô không cấp Panel nên chỉ khớp id trang.
        var gridCells = await db.StageTasks.AsNoTracking()
            .CountAsync(t => t.PageId != null && targetIds.Contains(t.PageId.Value) && !NotStarted.Contains(t.Status), ct);
        return gridCells > 0
            ? $"Không thể xoá {what}: đang có {gridCells} ô trên lưới giao việc đã bắt đầu làm hoặc đã duyệt."
            : null;
    }

    /// <summary>Người nhận thông báo "đã nộp": Editor của Series (D10); nếu chưa có Editor thì Producer của Studio. Loại trừ người nộp.</summary>
    public static async Task<List<Guid>> ReviewerUserIdsAsync(
        IPanelForgeDbContext db, Guid workspaceId, Guid seriesId, Guid excludeUserId, CancellationToken ct)
    {
        var editors = (await SeriesRoles.UserIdsWithRoleAsync(db, workspaceId, seriesId, WorkspaceRole.Editor, ct))
            .Where(id => id != excludeUserId).ToList();
        return editors.Count > 0
            ? editors
            : (await SeriesRoles.StudioProducerIdsAsync(db, workspaceId, ct)).Where(id => id != excludeUserId).ToList();
    }

    /// <summary>
    /// Giao việc trong Series = người nhận thành thành viên Series (role = role Workspace), để quyền theo Series
    /// không chặn chính việc vừa giao. Từng bị gỡ thì thêm dòng mới (unique index chỉ áp cho dòng chưa xoá mềm);
    /// không tự xoá khi việc kết thúc. Lưu cùng SaveChanges của handler.
    /// </summary>
    public static async Task EnsureSeriesMemberAsync(
        IPanelForgeDbContext db, Guid seriesId, Guid userId, WorkspaceRole role, CancellationToken ct)
    {
        var existing = await db.SeriesMembers
            .FirstOrDefaultAsync(m => m.SeriesId == seriesId && m.UserId == userId && !m.IsDeleted, ct);

        if (existing is null) db.SeriesMembers.Add(SeriesMember.Create(seriesId, userId, role));
        else if (existing.Role != role) existing.ChangeRole(role);
    }
}

using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Assets.Common;

/// <summary>Ai được ghi một phiên bản artwork mới vào (Page, Panel, Stage): dùng chung cho upload và khôi phục bản cũ (ART-16).</summary>
internal static class ArtworkWriteRules
{
    /// <summary>
    /// Lý do bị từ chối (403) hoặc null nếu được ghi. Lưới V3: chương đã giao việc qua lưới thì xét theo ô (trang × công đoạn) —
    /// chỉ người đang làm ô (InProgress/ReworkRequired, đầu vào còn mới) hoặc người giữ ô đang chờ duyệt (Submitted) chuẩn bị
    /// nộp bản mới (BR-27, chốt 2026-12-03; lần nộp đang chờ đã chụp phiên bản cũ nên không bị đổi); ô chưa giao chỉ Producer. Chương chưa dùng lưới:
    /// Owner/Producer/Artist của Series.
    /// </summary>
    public static async Task<string?> DeniedReasonAsync(
        IPanelForgeDbContext db, Chapter chapter, Guid workspaceId, Guid stageId, Guid pageId, Guid? panelId, Guid userId,
        CancellationToken ct)
    {
        var usesGrid = await db.StageTasks.AnyAsync(
            t => t.ChapterId == chapter.Id && t.Status != StageTaskStatus.Cancelled, ct);
        if (usesGrid)
        {
            var cell = await (from t in db.StageTasks.AsNoTracking()
                              join l in db.StageTaskLots.AsNoTracking() on t.LotId equals (Guid?)l.Id
                              where t.ChapterId == chapter.Id && t.PipelineStageId == stageId && t.PageId == pageId &&
                                    t.Status != StageTaskStatus.Cancelled
                              select new { t.Status, t.IsInputOutdated, l.AssigneeUserId }).FirstOrDefaultAsync(ct);
            var holdsCell = cell is not null && cell.AssigneeUserId == userId && !cell.IsInputOutdated &&
                            (cell.Status == StageTaskStatus.InProgress || cell.Status == StageTaskStatus.ReworkRequired ||
                             cell.Status == StageTaskStatus.Submitted);
            var producerOnFreeCell = cell is null && await db.WorkspaceMembers.AsNoTracking().AnyAsync(m =>
                m.WorkspaceId == workspaceId && m.UserId == userId && m.Status == WorkspaceMemberStatus.Active &&
                m.Role == WorkspaceRole.Producer, ct);
            return holdsCell || producerOnFreeCell
                ? null
                : "Chỉ người đang làm ô (trang × công đoạn) này trên lưới giao việc mới tải được artwork.";
        }

        // Chương chưa có lưới (trước Gate 1): Owner / Producer Workspace / Artist-Producer của Series ghi trực tiếp.
        var canWrite = userId != Guid.Empty && (
            (db.StudioWorkspaces != null && await db.StudioWorkspaces.AsNoTracking().AnyAsync(w =>
                w.Id == workspaceId && (w.OwnerId == userId || w.CreatedBy == userId.ToString()), ct))
            || (db.WorkspaceMembers != null && await db.WorkspaceMembers.AsNoTracking().AnyAsync(m =>
                m.WorkspaceId == workspaceId && m.UserId == userId && m.Status == WorkspaceMemberStatus.Active &&
                m.Role == WorkspaceRole.Producer, ct)) // D10: Artist chỉ tính theo vai trò Series bên dưới
            || (db.SeriesMembers != null && await db.SeriesMembers.AsNoTracking().AnyAsync(sm =>
                sm.SeriesId == chapter.SeriesId && sm.UserId == userId &&
                (sm.Role == WorkspaceRole.Artist || sm.Role == WorkspaceRole.Producer), ct)));
        return canWrite ? null : "Chỉ thành viên Artist/Producer của Series mới được tải artwork khi chương chưa giao việc.";
    }

    /// <summary>Phiên bản kế tiếp của (Page, Panel, Stage) — chỉ thêm (BR-01); unique index chặn hai lần ghi trùng số.</summary>
    public static async Task<int> NextVersionAsync(
        IPanelForgeDbContext db, Guid pageId, Guid? panelId, Guid stageId, CancellationToken ct)
    {
        var versions = await db.AssetReferences.AsNoTracking()
            .Where(r => r.PageId == pageId && r.PanelId == panelId && r.PipelineStageId == stageId)
            .Select(r => r.VersionNumber).ToListAsync(ct);
        return versions.Count == 0 ? 1 : versions.Max() + 1;
    }

    /// <summary>ART-06: công đoạn vẽ sau Pencil (nét/màu) có thể làm lệch bóng thoại đã đặt → cần cờ Check Balloon Fit.</summary>
    public static async Task<bool> IsLaterArtStageAsync(IPanelForgeDbContext db, Guid seriesId, Guid stageId, CancellationToken ct)
    {
        if (stageId == Guid.Empty) return false;
        var stages = await TaskGridRules.LoadStagesAsync(db, seriesId, ct);
        var stage = stages.FirstOrDefault(s => s.Id == stageId);
        return stage is not null && TaskGridRules.IsLaterArtStage(stage, stages);
    }
}

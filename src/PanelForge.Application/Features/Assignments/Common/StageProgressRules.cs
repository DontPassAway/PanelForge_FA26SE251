using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.CanvasElements.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Assignments.Common;

/// <summary>Điều kiện nộp dùng chung của ô lưới (CF2, BR-05, BR-19, BR-20, ART-03).</summary>
internal static class StageProgressRules
{
    /// <summary>Vai trò sản xuất hình (Artist, Letterer): việc cả chương của họ làm theo từng Panel và tách trang được.</summary>
    public static bool IsProductionRole(WorkspaceRole role) => role is WorkspaceRole.Artist or WorkspaceRole.Letterer;

    /// <summary>
    /// Công đoạn đặt chữ (lớp chữ vector, BR-19/BR-31): stage dành cho Letterer, hoặc slug mặc định "letter"/"lettering".
    /// </summary>
    public static Task<bool> IsLetteringStageAsync(IPanelForgeDbContext db, Guid stageId, CancellationToken ct) =>
        db.PipelineStages.AsNoTracking().AnyAsync(
            s => s.Id == stageId &&
                 (s.AllowedRole == WorkspaceRole.Letterer || s.Slug == "letter" || s.Slug == "lettering"), ct);

    /// <summary>
    /// Điều kiện nộp của Artist (CF2): có Panel, thứ tự đọc hợp lệ, và mỗi trang có ảnh cả trang hoặc ảnh cho mọi Panel ở
    /// <paramref name="stageId"/>. Sau lần bị trả về (<paramref name="rejectedAt"/>) phải có bản tải lên MỚI hơn (BR-01).
    /// </summary>
    public static async Task<string?> ArtworkBlockReasonAsync(
        IPanelForgeDbContext db, Guid stageId, IReadOnlyList<Panel> panels, DateTime? rejectedAt, CancellationToken ct)
    {
        if (panels.Count == 0) return "Chưa có Panel (layout) nào để nộp.";

        if (panels.Any(p => p.ReadingOrder <= 0))
            return "Các panel cần có thứ tự đọc (reading order) hợp lệ trước khi nộp.";
        if (panels.GroupBy(p => p.PageId).Any(page => page.Select(p => p.ReadingOrder).Distinct().Count() != page.Count()))
            return "Có hai khung trùng thứ tự đọc trên cùng một trang. Đánh lại thứ tự đọc trước khi nộp.";

        var pageIds = panels.Select(p => p.PageId).Distinct().ToList();
        var uploads = await db.AssetReferences.AsNoTracking()
            .Where(r => r.PipelineStageId == stageId && pageIds.Contains(r.PageId) &&
                        (rejectedAt == null || r.CreatedAt >= rejectedAt))
            .Select(r => new { r.PageId, r.PanelId }).Distinct().ToListAsync(ct);

        // Trang đủ artwork khi có ảnh cả trang, hoặc mọi Panel (việc bao phủ) của trang đều có ảnh riêng
        var missing = pageIds.Count(pageId =>
            !uploads.Any(u => u.PageId == pageId && u.PanelId == null) &&
            panels.Where(p => p.PageId == pageId).Any(p => !uploads.Any(u => u.PanelId == p.Id)));
        return missing > 0
            ? $"{missing} trang chưa có artwork ở stage này: cần ảnh cả trang hoặc ảnh cho mọi Panel (sau lần bị trả về cần bản tải lên mới)."
            : null;
    }

    /// <summary>
    /// ART-03: nộp công đoạn vẽ đầu tiên (Pencil) khi mọi dòng thoại của các phân cảnh có mặt trên trang đã gắn vào một Panel.
    /// Phân cảnh có mặt trên trang = phân cảnh của các Panel trang đó; dòng đã gắn Panel ở trang khác vẫn tính là đã phủ.
    /// Trang chưa có Panel nào gắn phân cảnh thì xét mọi phân cảnh của chương (không để trang "chưa gắn gì" lọt qua).
    /// </summary>
    public static async Task<string?> ScriptCoverageBlockReasonAsync(
        IPanelForgeDbContext db, Guid chapterId, IReadOnlyList<Panel> pagePanels, CancellationToken ct)
    {
        var sceneIds = pagePanels.Where(p => p.SceneId != null).Select(p => p.SceneId!.Value).Distinct().ToList();
        var lines = db.ScriptLines.AsNoTracking()
            .Where(l => l.PanelId == null && l.DialogueText != null && l.DialogueText.Trim() != "");
        lines = sceneIds.Count > 0
            ? lines.Where(l => sceneIds.Contains(l.SceneId))
            : lines.Where(l => db.Scenes.Any(sc => sc.Id == l.SceneId && sc.ChapterId == chapterId));
        var uncovered = await lines.CountAsync(ct);
        return uncovered > 0
            ? $"Còn {uncovered} dòng thoại của phân cảnh trên trang chưa gắn vào khung nào (cần phủ 100% kịch bản trước khi nộp Pencil)."
            : null;
    }

    /// <summary>Cổng nộp Lettering theo danh sách trang (ô lưới cấp Trang): chữ khớp script, tràn chữ đã xác nhận, mọi dòng thoại có balloon.</summary>
    public static async Task<string?> LetteringPagesBlockReasonAsync(
        IPanelForgeDbContext db, IPageRepository pages, IReadOnlyList<Guid> pageIds, CancellationToken ct)
    {
        foreach (var pageId in pageIds)
        {
            var page = await pages.GetAsync(pageId, ct);
            if (page is null) continue;

            // ART-06: tranh dưới bóng vừa đổi thì người làm chữ phải xác nhận đã kiểm tra lại vị trí bóng trước khi nộp
            if (await BalloonFitRules.PendingReasonAsync(db, pageId, ct) is { } balloon) return balloon;

            var analysis = await LetteringPageAnalysis.AnalyzeAsync(db, page, ct);
            if (analysis.SubmissionBlockReason(page.PageNumber) is { } reason) return reason;

            // CF2 mục "Điều kiện nộp": mọi dòng thoại đã neo vào Panel của trang phải có balloon/caption/SFX đang hoạt động
            var bound = page.Elements.Values.Where(e => !e.IsRemoved && e.ScriptLineId.HasValue)
                .Select(e => e.ScriptLineId!.Value).ToHashSet();
            var anchored = await db.ScriptLines.AsNoTracking()
                .Where(l => l.PanelId != null &&
                            ((l.DialogueText != null && l.DialogueText.Trim() != "") ||
                             // SFX trong kịch bản cũng phải được đặt (chữ ở Text/StageDirection, không ở DialogueText)
                             (l.Kind == ScriptLineKind.Sfx &&
                              ((l.Text != null && l.Text.Trim() != "") || (l.StageDirection != null && l.StageDirection.Trim() != "")))) &&
                            db.Panels.Any(p => p.Id == l.PanelId && p.PageId == pageId))
                .Select(l => l.Id).ToListAsync(ct);
            var unlettered = anchored.Count(id => !bound.Contains(id));
            if (unlettered > 0)
                return $"Trang {page.PageNumber} chưa thể nộp Lettering: {unlettered} dòng thoại của panel chưa có balloon.";
        }

        return null;
    }
}

using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.CanvasElements.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Services;

namespace PanelForge.Application.Features.Assignments.Common;

/// <summary>Điều kiện nộp dùng chung của ô lưới (CF2, BR-05, BR-19, BR-20).</summary>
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
    /// Điều kiện nộp một trang của Artist (CF2, TASK-74.3): chỉ xét khung của chính trang đó. Sau Gate 1 tập khung của trang là tập khung
    /// của kịch bản, nên trang phải có khung; mỗi khung có thứ tự đọc không trùng, có vị trí trên trang và có ảnh ở
    /// <paramref name="stageId"/> (ảnh cả trang phủ mọi khung). Sau lần bị trả về (<paramref name="rejectedAt"/>) phải có bản tải lên MỚI hơn (BR-01).
    /// </summary>
    public static async Task<string?> ArtworkBlockReasonAsync(
        IPanelForgeDbContext db, Guid stageId, Guid pageId, IReadOnlyList<Panel> pagePanels, DateTime? rejectedAt, CancellationToken ct)
    {
        if (pagePanels.Count == 0) return "Trang chưa có khung nào theo kịch bản.";

        if (pagePanels.Any(p => p.ReadingOrder <= 0))
            return "Các khung cần có thứ tự đọc hợp lệ trước khi nộp.";
        if (pagePanels.Select(p => p.ReadingOrder).Distinct().Count() != pagePanels.Count)
            return "Có hai khung trùng thứ tự đọc trên cùng một trang. Đánh lại thứ tự đọc trước khi nộp.";

        var unplaced = pagePanels.Where(p => !PanelOverlap.HasArea(p.BoundingBox)).ToList();
        if (unplaced.Count > 0)
            return $"Khung {PanelNumbers(unplaced)} chưa có vị trí trên trang.";

        var uploads = await db.AssetReferences.AsNoTracking()
            .Where(r => r.PipelineStageId == stageId && r.PageId == pageId &&
                        (rejectedAt == null || r.CreatedAt >= rejectedAt))
            .Select(r => r.PanelId).Distinct().ToListAsync(ct);
        if (uploads.Contains(null)) return null;

        var undrawn = pagePanels.Where(p => !uploads.Contains(p.Id)).ToList();
        return undrawn.Count > 0
            ? $"Khung {PanelNumbers(undrawn)} chưa có artwork ở công đoạn này: cần ảnh cho từng khung hoặc ảnh cả trang (sau lần bị trả về cần bản tải lên mới)."
            : null;
    }

    private static string PanelNumbers(IEnumerable<Panel> panels) =>
        string.Join(", ", panels.Select(p => p.PanelNumber).Order());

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

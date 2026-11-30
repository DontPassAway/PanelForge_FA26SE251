using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.CanvasElements.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.SeriesMembers.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Common;

/// <summary>Chương + ngôn ngữ dịch đã chuẩn hoá + ấn bản (tracked) của một lệnh làm bản dịch.</summary>
internal sealed record EditionWorkContext(Chapter Chapter, Guid WorkspaceId, string Language, ChapterEdition Edition);

/// <summary>
/// BR-34: luật chung cho ấn bản dịch rẽ nhánh. Ngôn ngữ phải thuộc ReleaseLanguages và khác ngôn ngữ gốc; chương gốc phải đã
/// duyệt khóa (ChapterApproved hoặc đã phát hành) — mở lại chương thì mọi việc dịch dừng tới khi duyệt lại.
/// </summary>
internal static class EditionWorkGuard
{
    /// <summary>Nạp chương (kèm Series) và ấn bản; chưa xét đã mở hay quyền.</summary>
    public static async Task<Result<EditionWorkContext>> LoadAsync(
        IPanelForgeDbContext db, Guid chapterId, string? languageCode, CancellationToken ct)
    {
        var chapter = await db.Chapters.Include(c => c.Series).FirstOrDefaultAsync(c => c.Id == chapterId, ct);
        if (chapter is null)
            return Result<EditionWorkContext>.Failure($"Chương {chapterId} không tồn tại.", ResultErrorCodes.NotFound);

        var lang = ContentLanguages.Normalize(languageCode);
        if (string.IsNullOrWhiteSpace(languageCode) || lang is null || !chapter.Series.ReleaseLanguages.Contains(lang)
            || lang.Equals(chapter.Series.OriginalLanguage, StringComparison.OrdinalIgnoreCase))
            return Result<EditionWorkContext>.Failure(
                $"Ngôn ngữ '{languageCode}' không hợp lệ: phải thuộc ReleaseLanguages và khác ngôn ngữ gốc ('{chapter.Series.OriginalLanguage}').",
                ResultErrorCodes.Validation);

        if (chapter.Status == ChapterStatus.PreProduction)
            return Result<EditionWorkContext>.Failure(
                "Chương gốc phải vào giai đoạn sản xuất (InProduction) hoặc đã duyệt thì mới làm ấn bản dịch (BR-34).",
                ResultErrorCodes.Conflict);

        var edition = await db.ChapterEditions.FirstOrDefaultAsync(e => e.ChapterId == chapterId && e.LanguageCode == lang, ct);
        if (edition is null)
        {
            edition = ChapterEdition.Create(chapterId, lang, EditionStatus.Draft);
            db.ChapterEditions.Add(edition);
        }
        return Result<EditionWorkContext>.Success(new EditionWorkContext(chapter, chapter.Series.WorkspaceId, lang, edition));
    }

    /// <summary>Ấn bản đã mở, đang Draft, và <paramref name="userId"/> là người được giao hoặc Producer.</summary>
    public static async Task<Result<EditionWorkContext>> ForWriteAsync(
        IPanelForgeDbContext db, Guid chapterId, string? languageCode, Guid userId, CancellationToken ct)
    {
        var loaded = await LoadAsync(db, chapterId, languageCode, ct);
        if (!loaded.IsSuccess) return loaded;
        var ctx = loaded.Value!;

        if (!ctx.Edition.IsOpened)
            return Result<EditionWorkContext>.Failure(
                $"Ấn bản '{ctx.Language}' chưa được Producer mở cho chương này.", ResultErrorCodes.Conflict);
        if (ctx.Edition.Status != EditionStatus.Draft && ctx.Edition.Status != EditionStatus.InReview && ctx.Edition.Status != EditionStatus.EditorApproved)
            return Result<EditionWorkContext>.Failure(
                $"Ấn bản '{ctx.Language}' đang ở trạng thái {ctx.Edition.Status}, chỉ sửa được khi ở Draft, InReview hoặc EditorApproved (BR-34).",
                ResultErrorCodes.Conflict);
        if (ctx.Edition.AssigneeUserId != userId && !await IsProducerAsync(db, ctx.WorkspaceId, userId, ct))
            return Result<EditionWorkContext>.Failure(
                "Chỉ người được giao ấn bản này (hoặc Producer) mới sửa được bản dịch.", ResultErrorCodes.Forbidden);

        return loaded;
    }

    /// <summary>BR-20 trên lớp bản dịch: tràn chữ và đè Key Artwork Region của bản gốc (thứ tự đọc giữ theo bản gốc nên không xét).</summary>
    public static List<ElementWarningDto> LayerWarnings(Page page, string language, ReadingDirection direction) =>
        LetteringWarningRules.Evaluate(
            page.ActiveTranslationLayer(language)
                .Concat(page.Elements.Values.Where(e => !e.IsRemoved && e.ElementType == LetteringWarningRules.KeyRegionType))
                .ToList(),
            direction, new Dictionary<Guid, (int, int)>());

    /// <summary>Kiểm tra bóng trên lớp dịch có bị lệch với bóng gốc (đã đổi chữ hoặc bóng gốc đã bị xoá) hay không.</summary>
    public static bool IsSourceChanged(Page page, ElementState e) =>
        e.SourceElementId is { } sid
        && (!page.Elements.TryGetValue(sid, out var source) || source.IsRemoved
            || (source.RenderedText ?? source.Content) != e.SourceText);

    /// <summary>Bóng lớp bản dịch → DTO. IsSourceChanged: chữ bóng gốc đã khác lúc rẽ nhánh, hoặc bóng gốc đã bị xóa.</summary>
    public static TranslationElementDto ToDto(Page page, ElementState e)
    {
        var changed = IsSourceChanged(page, e);
        return new TranslationElementDto(e.ElementId, e.SourceElementId, e.ElementType, e.X, e.Y, e.Width, e.Height,
            e.Rotation, e.ZIndex, e.Content, e.Style, e.ScriptLineId, e.SourceText, changed, e.OverflowAckReason, e.Version);
    }

    /// <summary>Người được giao phải là Letterer, Writer hoặc Artist của Series (D10). Null = hợp lệ.</summary>
    public static async Task<string?> AssigneeErrorAsync(
        IPanelForgeDbContext db, EditionWorkContext ctx, Guid assigneeUserId, CancellationToken ct)
    {
        var role = await SeriesRoles.RoleOfAsync(db, ctx.WorkspaceId, ctx.Chapter.SeriesId, assigneeUserId, ct);
        return role is WorkspaceRole.Letterer or WorkspaceRole.Writer or WorkspaceRole.Artist
            ? null
            : "Người làm bản dịch phải là Letterer, Writer hoặc Artist của Series.";
    }

    /// <summary>Báo người được giao (dùng loại AssignmentAssigned, gắn chương).</summary>
    public static Notification AssignedNotification(EditionWorkContext ctx, Guid assigneeUserId) =>
        Notification.Create(assigneeUserId, NotificationType.AssignmentAssigned,
            $"Được giao dịch ấn bản {ctx.Language.ToUpperInvariant()}",
            $"Chương {ctx.Chapter.ChapterNumber} của \"{ctx.Chapter.Series.Title}\" cần làm bản {ctx.Language.ToUpperInvariant()}.",
            chapterId: ctx.Chapter.Id);

    public static async Task<bool> IsProducerAsync(IPanelForgeDbContext db, Guid workspaceId, Guid userId, CancellationToken ct) =>
        await db.StudioWorkspaces.AsNoTracking().AnyAsync(w => w.Id == workspaceId && w.OwnerId == userId, ct)
        || await db.WorkspaceMembers.AsNoTracking().AnyAsync(m => m.WorkspaceId == workspaceId && m.UserId == userId
            && m.Role == WorkspaceRole.Producer && m.Status == WorkspaceMemberStatus.Active, ct);

    /// <summary>
    /// Rẽ nhánh lười lớp bản dịch cho một trang khi trang đã qua Gate 2 và được ghi/nộp lần đầu.
    /// Nếu gặp xung đột phiên bản (ConcurrentPageUpdateException), tải lại Page aggregate: nếu lớp dịch đã có
    /// do request đồng thời tạo thì trả về page đã tải lại, không ném 500.
    /// </summary>
    public static async Task<Page> EnsurePageTranslationLayerAsync(
        IPageRepository pages, Page pageAgg, string language, Guid userId, CancellationToken ct)
    {
        if (pageAgg.TranslationLayers.ContainsKey(language))
            return pageAgg;

        var branched = pageAgg.BranchTranslationLayer(language, userId);
        if (branched > 0)
        {
            try
            {
                await pages.SaveAsync(pageAgg, ct);
            }
            catch (ConcurrentPageUpdateException)
            {
                var reloaded = await pages.GetAsync(pageAgg.Id, ct);
                if (reloaded is not null && reloaded.TranslationLayers.ContainsKey(language))
                {
                    return reloaded;
                }
                throw;
            }
        }
        return pageAgg;
    }

    /// <summary>
    /// Nạp StageTasks, Panels, Assignments cho toàn bộ trang của chương một lần và tính Gate 2 trong bộ nhớ.
    /// Loại bỏ N+1 query.
    /// </summary>
    public static async Task<Dictionary<Guid, bool>> BatchCheckPageGate2Async(
        IPanelForgeDbContext db, Chapter chapter, IReadOnlyList<Guid> pageIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, bool>();
        if (chapter.Status == ChapterStatus.ChapterApproved || chapter.Status == ChapterStatus.HandedOffAndPublished)
        {
            foreach (var id in pageIds) result[id] = true;
            return result;
        }

        if (chapter.Status != ChapterStatus.InProduction)
        {
            foreach (var id in pageIds) result[id] = false;
            return result;
        }

        var allTasks = await db.StageTasks.AsNoTracking()
            .Where(t => t.ChapterId == chapter.Id && t.Status != StageTaskStatus.Cancelled)
            .ToListAsync(ct);
        var tasksByPage = allTasks.Where(t => t.PageId.HasValue).ToLookup(t => t.PageId!.Value);

        var allPanels = await db.Panels.AsNoTracking()
            .Where(p => pageIds.Contains(p.PageId))
            .Select(p => new { p.Id, p.PageId })
            .ToListAsync(ct);
        var panelToPage = allPanels.ToDictionary(p => p.Id, p => p.PageId);

        var allAssignments = await db.Assignments.AsNoTracking()
            .Where(a => a.ChapterId == chapter.Id && a.CancelReason == null)
            .ToListAsync(ct);

        var assignmentsByPage = new Dictionary<Guid, List<Assignment>>();
        foreach (var id in pageIds)
        {
            assignmentsByPage[id] = new List<Assignment>();
        }
        foreach (var a in allAssignments)
        {
            if (a.EntityType == WorkflowEntityType.Page && assignmentsByPage.TryGetValue(a.TargetEntityId, out var pageList))
            {
                pageList.Add(a);
            }
            else if (a.EntityType == WorkflowEntityType.Panel && panelToPage.TryGetValue(a.TargetEntityId, out var pgId) && assignmentsByPage.TryGetValue(pgId, out var panelPageList))
            {
                panelPageList.Add(a);
            }
        }

        foreach (var id in pageIds)
        {
            result[id] = ComputeIsPageGate2Approved(
                chapter.Status, id, tasksByPage[id].ToList(), assignmentsByPage[id]);
        }

        return result;
    }

    /// <summary>
    /// Hàm tính toán thuần trạng thái Gate 2 của một trang trong bộ nhớ.
    /// </summary>
    public static bool ComputeIsPageGate2Approved(
        ChapterStatus chapterStatus,
        Guid pageId,
        IReadOnlyList<StageTask> pageTasks,
        IReadOnlyList<Assignment> pageAssignments)
    {
        if (chapterStatus == ChapterStatus.ChapterApproved || chapterStatus == ChapterStatus.HandedOffAndPublished)
            return true;

        if (chapterStatus != ChapterStatus.InProduction)
            return false;

        if (pageTasks.Count > 0)
            return pageTasks.All(t => t.Status == StageTaskStatus.Approved);

        if (pageAssignments.Count > 0)
            return pageAssignments.All(a => a.Status == AssignmentStatus.Approved);

        return false;
    }

    /// <summary>
    /// TASK-10.6: Kiểm tra trang bản gốc đã qua Gate 2 (Quality &amp; Composite Gate) hay chưa.
    /// Nếu chương đã duyệt (ChapterApproved hoặc HandedOffAndPublished), mọi trang xem như đã qua Gate 2.
    /// Nếu chương InProduction, trang qua Gate 2 khi mọi tác vụ (StageTasks hoặc Assignments) của trang đó đã Approved.
    /// </summary>
    public static async Task<bool> IsPageGate2ApprovedAsync(
        IPanelForgeDbContext db, Chapter chapter, Guid pageId, CancellationToken ct)
    {
        if (chapter.Status == ChapterStatus.ChapterApproved || chapter.Status == ChapterStatus.HandedOffAndPublished)
            return true;

        if (chapter.Status != ChapterStatus.InProduction)
            return false;

        // 1. Kiểm tra StageTasks trên lưới nếu có
        var pageTasks = await db.StageTasks.AsNoTracking()
            .Where(t => t.ChapterId == chapter.Id && t.PageId == pageId && t.Status != StageTaskStatus.Cancelled)
            .ToListAsync(ct);

        if (pageTasks.Count > 0)
            return pageTasks.All(t => t.Status == StageTaskStatus.Approved);

        // 2. Kiểm tra Assignments của trang hoặc các Panel thuộc trang
        var panelIds = await db.Panels.AsNoTracking()
            .Where(p => p.PageId == pageId)
            .Select(p => p.Id)
            .ToListAsync(ct);

        var assignments = await db.Assignments.AsNoTracking()
            .Where(a => a.ChapterId == chapter.Id &&
                ((a.EntityType == WorkflowEntityType.Page && a.TargetEntityId == pageId) ||
                 (a.EntityType == WorkflowEntityType.Panel && panelIds.Contains(a.TargetEntityId))) &&
                a.CancelReason == null)
            .ToListAsync(ct);

        return ComputeIsPageGate2Approved(chapter.Status, pageId, pageTasks, assignments);
    }

    /// <summary>
    /// TASK-10.6: Điểm kiểm tra duy nhất cho điều kiện nộp trang bản dịch.
    /// Mọi bóng của trang phải có chữ dịch, không bóng nào Stale/IsSourceChanged, không tràn chữ cứng.
    /// Nơi thay thế khi TASK-10.3 TranslationDisposition được triển khai.
    /// </summary>
    public static Result<bool> ValidatePageSubmission(
        Page pageAgg, string language, ReadingDirection direction, int pageNumber)
    {
        var activeElements = pageAgg.ActiveTranslationLayer(language);
        var originalTextElements = pageAgg.Elements.Values
            .Where(e => !e.IsRemoved && Page.TextElementTypes.Contains(e.ElementType))
            .ToList();

        if (originalTextElements.Count > 0 && activeElements.Count == 0)
            return Result<bool>.Failure(
                $"Trang {pageNumber} chưa có bóng thoại bản dịch nào.",
                ResultErrorCodes.Conflict);

        var missingBalloons = new List<string>();
        var staleBalloons = new List<string>();

        foreach (var e in activeElements)
        {
            if (string.IsNullOrWhiteSpace(e.Content))
                missingBalloons.Add($"Element {e.ElementId}");

            if (IsSourceChanged(pageAgg, e))
                staleBalloons.Add($"Element {e.ElementId}");
        }

        if (missingBalloons.Count > 0)
            return Result<bool>.Failure(
                $"Trang {pageNumber} còn {missingBalloons.Count} bóng thoại chưa có bản dịch: {string.Join(", ", missingBalloons)}.",
                ResultErrorCodes.Conflict);

        if (staleBalloons.Count > 0)
            return Result<bool>.Failure(
                $"Trang {pageNumber} có {staleBalloons.Count} bóng thoại bị lệch với bản gốc (Stale / IsSourceChanged): {string.Join(", ", staleBalloons)}.",
                ResultErrorCodes.Conflict);

        var warnings = LayerWarnings(pageAgg, language, direction);
        var hardOverflow = warnings.FirstOrDefault(w => w.Code == LetteringWarningRules.TextOverflow);
        if (hardOverflow is not null)
            return Result<bool>.Failure(
                $"Trang {pageNumber} có bóng thoại bị tràn chữ cứng (vượt quá dung lượng bóng): {hardOverflow.Message}",
                ResultErrorCodes.Conflict);

        return Result<bool>.Success(true);
    }
}

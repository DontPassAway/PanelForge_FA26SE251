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

    /// <summary>Ấn bản đã mở và đang ở trạng thái còn sửa được; chưa xét người làm.</summary>
    public static async Task<Result<EditionWorkContext>> ForEditableEditionAsync(
        IPanelForgeDbContext db, Guid chapterId, string? languageCode, CancellationToken ct)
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
        return loaded;
    }

    /// <summary>
    /// Ấn bản sửa được và <paramref name="userId"/> là người dịch của trang <paramref name="pageId"/>
    /// (người được chia trang, không thì người phụ trách chính của ấn bản).
    /// </summary>
    public static async Task<Result<EditionWorkContext>> ForWriteAsync(
        IPanelForgeDbContext db, Guid chapterId, string? languageCode, Guid pageId, Guid userId, CancellationToken ct)
    {
        var loaded = await ForEditableEditionAsync(db, chapterId, languageCode, ct);
        if (!loaded.IsSuccess) return loaded;
        if (await PageTranslatorAsync(db, loaded.Value!.Edition, pageId, ct) != userId)
            return Result<EditionWorkContext>.Failure(
                "Chỉ người được giao dịch trang này mới có quyền chỉnh sửa bản dịch.", ResultErrorCodes.Forbidden);
        return loaded;
    }

    /// <summary>Người dịch của một trang: người được Producer chia trang, không thì người phụ trách chính của ấn bản.</summary>
    public static async Task<Guid?> PageTranslatorAsync(
        IPanelForgeDbContext db, ChapterEdition edition, Guid pageId, CancellationToken ct) =>
        await db.PageTranslationReviews.AsNoTracking()
            .Where(r => r.EditionId == edition.Id && r.PageId == pageId)
            .Select(r => r.AssigneeUserId)
            .FirstOrDefaultAsync(ct)
        ?? edition.AssigneeUserId;

    /// <summary>Người dịch của từng trang (khoá = id trang) theo cùng quy tắc với <see cref="PageTranslatorAsync"/>.</summary>
    public static async Task<Dictionary<Guid, Guid?>> PageTranslatorsAsync(
        IPanelForgeDbContext db, ChapterEdition edition, IReadOnlyCollection<Guid> pageIds, CancellationToken ct)
    {
        var assigned = await db.PageTranslationReviews.AsNoTracking()
            .Where(r => r.EditionId == edition.Id && r.AssigneeUserId != null)
            .ToDictionaryAsync(r => r.PageId, r => r.AssigneeUserId, ct);
        return pageIds.ToDictionary(id => id, id => assigned.GetValueOrDefault(id) ?? edition.AssigneeUserId);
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

    /// <summary>Quyết định 11: Người được giao bắt buộc phải là Letterer của Series. Null = hợp lệ.</summary>
    public static async Task<string?> AssigneeErrorAsync(
        IPanelForgeDbContext db, EditionWorkContext ctx, Guid assigneeUserId, CancellationToken ct)
    {
        var role = await SeriesRoles.RoleOfAsync(db, ctx.WorkspaceId, ctx.Chapter.SeriesId, assigneeUserId, ct);
        return role == WorkspaceRole.Letterer
            ? null
            : "Người làm bản dịch phải là Letterer của Series.";
    }

    /// <summary>Báo người được giao (dùng loại AssignmentAssigned, gắn chương).</summary>
    public static Notification AssignedNotification(EditionWorkContext ctx, Guid assigneeUserId) =>
        Notification.Create(assigneeUserId, NotificationType.AssignmentAssigned,
            $"Được giao dịch ấn bản {ctx.Language.ToUpperInvariant()}",
            $"Chương {ctx.Chapter.ChapterNumber} của \"{ctx.Chapter.Series.Title}\" cần làm bản {ctx.Language.ToUpperInvariant()}.",
            chapterId: ctx.Chapter.Id);

    /// <summary>Quyết định 15: Báo người cũ khi bị đổi người làm ấn bản dịch.</summary>
    public static Notification UnassignedNotification(EditionWorkContext ctx, Guid oldAssigneeUserId) =>
        Notification.Create(oldAssigneeUserId, NotificationType.AssignmentUnassigned,
            $"Rút phân công dịch ấn bản {ctx.Language.ToUpperInvariant()}",
            $"Bạn không còn phụ trách bản dịch {ctx.Language.ToUpperInvariant()} của Chương {ctx.Chapter.ChapterNumber} (\"{ctx.Chapter.Series.Title}\").",
            chapterId: ctx.Chapter.Id);

    /// <summary>
    /// Quyết định 12: Khi Letterer sửa bóng dịch làm mất Approved trên trang đã duyệt,
    /// gửi 1 thông báo cho mỗi Producer và Editor của series (không gửi cho chính người sửa).
    /// </summary>
    public static async Task NotifyPageDemotedAsync(
        IPanelForgeDbContext db,
        Chapter chapter,
        Guid workspaceId,
        int pageNumber,
        string language,
        Guid actorUserId,
        CancellationToken ct)
    {
        var recipients = new HashSet<Guid>();
        recipients.UnionWith(await SeriesRoles.GetSeriesAndStudioProducerIdsAsync(db, chapter.SeriesId, ct));
        recipients.UnionWith(await SeriesRoles.UserIdsWithRoleAsync(db, workspaceId, chapter.SeriesId, WorkspaceRole.Editor, ct));
        recipients.Remove(actorUserId);

        var langUpper = language.ToUpperInvariant();
        var title = $"Bản dịch trang {pageNumber} bị hạ duyệt";
        var message = $"Trang {pageNumber} ({langUpper}) của Chương {chapter.ChapterNumber} (\"{chapter.Series.Title}\") đã bị hạ về InProgress do người dịch chỉnh sửa lại.";

        foreach (var userId in recipients)
        {
            db.Notifications.Add(Notification.Create(
                userId, NotificationType.PageTranslationDemoted, title, message, chapterId: chapter.Id));
        }
    }

    public static async Task<bool> IsProducerAsync(IPanelForgeDbContext db, Guid workspaceId, Guid userId, CancellationToken ct) =>
        await db.StudioWorkspaces.AsNoTracking().AnyAsync(w => w.Id == workspaceId && w.OwnerId == userId, ct)
        || await db.WorkspaceMembers.AsNoTracking().AnyAsync(m => m.WorkspaceId == workspaceId && m.UserId == userId
            && m.Role == WorkspaceRole.Producer && m.Status == WorkspaceMemberStatus.Active, ct);

    /// <summary>
    /// Chỉ Producer của Series/Studio mở ấn bản và đổi người dịch. Admin nền tảng không có quyền này
    /// (Admin là bên bán dịch vụ cho Studio, không can thiệp nội dung — Kiên chốt 01/12).
    /// </summary>
    public static async Task<bool> IsSeriesProducerAsync(
        IPanelForgeDbContext db, Guid workspaceId, Guid seriesId, Guid userId, CancellationToken ct)
    {
        var producerIds = await SeriesRoles.GetSeriesAndStudioProducerIdsAsync(db, seriesId, ct);
        if (producerIds.Contains(userId)) return true;

        return await IsProducerAsync(db, workspaceId, userId, ct);
    }

    /// <summary>
    /// Quyết định 14 (Kiên chốt lại 01/12): Điều kiện mở ấn bản (OpenEditionCommand):
    /// Cho mở khi chương gốc đã ChapterApproved / phát hành HOẶC chương đang sản xuất mà
    /// công đoạn Pencil (công đoạn vẽ đầu tiên) đã được duyệt cho mọi trang. Bản dịch làm độc lập với
    /// chữ gốc nên không cần đợi Lettering gốc hay các công đoạn vẽ sau.
    /// Chương Tiền SX -> 409 Conflict.
    /// Chưa đủ duyệt -> 409 Conflict nêu số trang/công đoạn chưa duyệt.
    /// </summary>
    public static async Task<Result<bool>> ValidateCanOpenEditionAsync(
        IPanelForgeDbContext db, Chapter chapter, CancellationToken ct)
    {
        if (chapter.Status == ChapterStatus.PreProduction)
        {
            return Result<bool>.Failure(
                "Chương đang ở giai đoạn tiền sản xuất (PreProduction), chưa thể mở ấn bản dịch.",
                ResultErrorCodes.Conflict);
        }

        if (chapter.Status == ChapterStatus.ChapterApproved || chapter.Status == ChapterStatus.HandedOffAndPublished)
        {
            return Result<bool>.Success(true);
        }

        // chapter.Status == ChapterStatus.InProduction:
        // Kiểm tra bước hội hoạ (các công đoạn vẽ trước công đoạn Lettering trong pipeline của series)
        var pages = await db.Pages.AsNoTracking()
            .Where(p => p.ChapterId == chapter.Id && !p.IsDeleted)
            .OrderBy(p => p.PageNumber)
            .ToListAsync(ct);

        if (pages.Count == 0)
        {
            return Result<bool>.Failure("Chương chưa có trang nào để mở ấn bản dịch.", ResultErrorCodes.Conflict);
        }

        var stages = (await TaskGrid.Common.TaskGridRules.LoadStagesAsync(db, chapter.SeriesId, ct))
            .Where(s => s.IsEnabled).ToList();

        // Quyết định 14: công đoạn Pencil = công đoạn đầu tiên của Artist trong pipeline của series.
        var pencilStage = stages.Where(s => s.AllowedRole == WorkspaceRole.Artist)
            .OrderBy(s => s.StageOrder).FirstOrDefault();

        var artStageIds = pencilStage is null ? [] : new HashSet<Guid> { pencilStage.Id };
        var pageIds = pages.Select(p => p.Id).ToList();

        // 1. Kiểm tra StageTasks (V3)
        var allTasks = await db.StageTasks.AsNoTracking()
            .Where(t => t.ChapterId == chapter.Id && t.Status != StageTaskStatus.Cancelled)
            .ToListAsync(ct);

        var artTasks = allTasks.Where(t => t.PageId.HasValue && pageIds.Contains(t.PageId.Value)
            && (artStageIds.Count == 0 || artStageIds.Contains(t.PipelineStageId))).ToList();

        // 2. Kiểm tra Assignments (V2) nếu không có StageTasks
        if (artTasks.Count == 0)
        {
            var allAssignments = await db.Assignments.AsNoTracking()
                .Where(a => a.ChapterId == chapter.Id && a.CancelReason == null)
                .ToListAsync(ct);

            var artAssignments = allAssignments.Where(a =>
                (artStageIds.Count == 0 ? a.AssignedRole == WorkspaceRole.Artist : artStageIds.Contains(a.PipelineStageId)))
                .ToList();

            if (artAssignments.Count == 0)
            {
                return Result<bool>.Failure(
                    "Chương đang sản xuất nhưng chưa có công đoạn vẽ nào được tạo hoặc duyệt.",
                    ResultErrorCodes.Conflict);
            }

            var unapprovedAssignments = artAssignments.Where(a => a.Status != AssignmentStatus.Approved).ToList();
            if (unapprovedAssignments.Count > 0)
            {
                var unapprovedStageNames = stages.Where(s => unapprovedAssignments.Any(a => a.PipelineStageId == s.Id))
                    .Select(s => s.Name).Distinct().ToList();
                var unapprovedCount = unapprovedAssignments.Count;
                return Result<bool>.Failure(
                    $"Chưa đủ điều kiện mở ấn bản dịch: còn {unapprovedCount} công việc vẽ chưa được duyệt ({string.Join(", ", unapprovedStageNames)}).",
                    ResultErrorCodes.Conflict);
            }

            return Result<bool>.Success(true);
        }

        // Với StageTasks:
        var unapprovedTasks = artTasks.Where(t => t.Status != StageTaskStatus.Approved).ToList();
        if (unapprovedTasks.Count > 0)
        {
            var unapprovedPageIds = unapprovedTasks.Select(t => t.PageId!.Value).Distinct().ToHashSet();
            var unapprovedStageNames = stages.Where(s => unapprovedTasks.Any(t => t.PipelineStageId == s.Id))
                .Select(s => s.Name).Distinct().ToList();

            return Result<bool>.Failure(
                $"Chưa đủ điều kiện mở ấn bản dịch: còn {unapprovedPageIds.Count} trang có công đoạn vẽ chưa được duyệt ({string.Join(", ", unapprovedStageNames)}).",
                ResultErrorCodes.Conflict);
        }

        // Kiểm tra đủ số trang: mọi trang phải có ít nhất 1 art task đã duyệt
        var pagesWithTasks = artTasks.Select(t => t.PageId!.Value).Distinct().ToHashSet();
        var missingPages = pages.Where(p => !pagesWithTasks.Contains(p.Id)).ToList();
        if (missingPages.Count > 0)
        {
            return Result<bool>.Failure(
                $"Chưa đủ điều kiện mở ấn bản dịch: còn {missingPages.Count} trang chưa có công đoạn vẽ nào được duyệt.",
                ResultErrorCodes.Conflict);
        }

        return Result<bool>.Success(true);
    }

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

    /// <summary>Ánh xạ thoại qua Panel. Dòng chưa neo chỉ dùng Scene khi xác định được đúng một trang.</summary>
    public static async Task<HashSet<Guid>> PagesWithScriptDialogueAsync(
        IPanelForgeDbContext db, Guid chapterId, CancellationToken ct)
    {
        var lines = await db.ScriptLines.AsNoTracking()
            .Where(l => l.Scene.ChapterId == chapterId
                && (l.Kind == ScriptLineKind.Dialogue || l.Kind == ScriptLineKind.Thought))
            .Select(l => new { l.SceneId, l.PanelId, PageId = l.Panel == null ? (Guid?)null : l.Panel.PageId })
            .ToListAsync(ct);
        var pageIds = lines.Where(l => l.PageId.HasValue).Select(l => l.PageId!.Value).ToHashSet();
        var unplacedSceneIds = lines.Where(l => l.PanelId == null).Select(l => l.SceneId).ToHashSet();
        if (unplacedSceneIds.Count == 0) return pageIds;

        var chapterPages = await db.Pages.AsNoTracking().Where(p => p.ChapterId == chapterId)
            .Select(p => p.Id).ToListAsync(ct);
        var scenePages = (await db.Panels.AsNoTracking()
                .Where(p => p.SceneId.HasValue && unplacedSceneIds.Contains(p.SceneId.Value) && chapterPages.Contains(p.PageId))
                .Select(p => new { SceneId = p.SceneId!.Value, p.PageId }).Distinct().ToListAsync(ct))
            .ToLookup(p => p.SceneId, p => p.PageId);
        foreach (var sceneId in unplacedSceneIds)
        {
            var candidates = scenePages[sceneId].ToList();
            if (candidates.Count == 1) pageIds.Add(candidates[0]);
            else if (chapterPages.Count == 1) pageIds.Add(chapterPages[0]);
        }
        return pageIds;
    }

    public static bool IsMissingDialogueBalloons(Page page, bool hasScriptDialogue) =>
        hasScriptDialogue && !page.Elements.Values.Any(e => !e.IsRemoved
            && (e.ElementType is "SPEECH_BALLOON" or "THOUGHT_BALLOON")
            && !string.IsNullOrWhiteSpace(e.RenderedText ?? e.Content));

    /// <summary>Chặn trang thiếu bóng thoại gốc, bóng dịch chưa có chữ hoặc tràn chữ cứng.</summary>
    public static Result<bool> ValidatePageSubmission(
        Page pageAgg, string language, ReadingDirection direction, int pageNumber, bool hasScriptDialogue)
    {
        if (IsMissingDialogueBalloons(pageAgg, hasScriptDialogue))
            return Result<bool>.Failure(
                $"Kịch bản trang {pageNumber} có thoại nhưng chưa đặt bóng thoại gốc.", ResultErrorCodes.Conflict);

        var activeElements = pageAgg.ActiveTranslationLayer(language);
        var originalTextElements = pageAgg.Elements.Values
            .Where(e => !e.IsRemoved && Page.TextElementTypes.Contains(e.ElementType))
            .ToList();

        if (originalTextElements.Count > 0 && activeElements.Count == 0)
            return Result<bool>.Failure(
                $"Trang {pageNumber} chưa có bóng thoại bản dịch nào.",
                ResultErrorCodes.Conflict);

        var missingBalloons = activeElements
            .Where(e => string.IsNullOrWhiteSpace(e.Content))
            .Select(e => $"Element {e.ElementId}")
            .ToList();

        if (missingBalloons.Count > 0)
            return Result<bool>.Failure(
                $"Trang {pageNumber} còn {missingBalloons.Count} bóng thoại chưa có bản dịch: {string.Join(", ", missingBalloons)}.",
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

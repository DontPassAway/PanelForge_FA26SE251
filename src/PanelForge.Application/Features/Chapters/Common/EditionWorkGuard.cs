using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.AiAgents.Common;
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
/// BR-34: mở ấn bản độc lập với tiến độ. Quyền sửa bản dịch phụ thuộc người được giao và nguồn từng trang.
/// </summary>
internal static class EditionWorkGuard
{
    /// <summary>Nạp chương (kèm Series) và ấn bản; chưa xét đã mở hay quyền.</summary>
    public static async Task<Result<EditionWorkContext>> LoadAsync(
        IPanelForgeDbContext db, Guid chapterId, string? languageCode, CancellationToken ct, bool allowPreProduction = false)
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

        if (chapter.Status == ChapterStatus.Archived || (chapter.Status == ChapterStatus.PreProduction && !allowPreProduction))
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
        var locks = await PageTranslationLocksAsync(db, loaded.Value.Chapter, [pageId], ct);
        if (locks[pageId] is { } reason)
            return Result<EditionWorkContext>.Failure(TranslationLockMessage(reason), ResultErrorCodes.Conflict);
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
                .Where(e => e.EffectiveDisposition != TranslationDisposition.NotApplicable)
                .Concat(page.Elements.Values.Where(e => !e.IsRemoved && e.ElementType == LetteringWarningRules.KeyRegionType))
                .ToList(),
            direction, new Dictionary<Guid, (int, int)>());

    /// <summary>Kiểm tra bóng trên lớp dịch có bị lệch với bóng gốc (đã đổi chữ hoặc bóng gốc đã bị xoá) hay không.</summary>
    public static bool IsSourceChanged(Page page, ElementState e) =>
        e.SourceElementId is { } sid
        && (!page.Elements.TryGetValue(sid, out var source) || source.IsRemoved
            || (source.RenderedText ?? source.Content) != e.SourceText);

    // Only translation element revisions participate. Original-layer changes are informational (BC-01).
    public static string TranslationLayerFingerprint(Page page, string language) =>
        AiContentValidator.Sha256(AiJson.Serialize(page.ActiveTranslationLayer(language)
            .OrderBy(element => element.ElementId)
            .Select(element => new { element.ElementId, element.Version })));

    /// <summary>Bóng lớp bản dịch → DTO. IsSourceChanged: chữ bóng gốc đã khác lúc rẽ nhánh, hoặc bóng gốc đã bị xóa.</summary>
    public static TranslationElementDto ToDto(Page page, ElementState e)
    {
        var changed = IsSourceChanged(page, e);
        return new TranslationElementDto(e.ElementId, e.SourceElementId, e.ElementType, e.X, e.Y, e.Width, e.Height,
            e.Rotation, e.ZIndex, e.Content, e.Style, e.ScriptLineId, e.SourceText, changed, e.OverflowAckReason, e.Version,
            e.EffectiveDisposition, e.DispositionReason, e.ProviderUsed, e.IsFallbackUsed, e.IsHumanEdited,
            e.Gloss, e.GlossX, e.GlossY);
    }

    /// <summary>Quyết định 11: Người được giao bắt buộc phải là Letterer của Series. Null = hợp lệ.</summary>
    public static async Task<string?> AssigneeErrorAsync(
        IPanelForgeDbContext db, EditionWorkContext ctx, Guid assigneeUserId, CancellationToken ct)
    {
        var role = await SeriesRoles.RoleOfAsync(db, ctx.WorkspaceId, ctx.Chapter.SeriesId, assigneeUserId, ct);
        // Quyết định 2026-12-06 (Plan 19): series dùng AI không có Letterer, Editor tự chèn chữ và dịch trước khi nộp chương.
        if (role == WorkspaceRole.Letterer || (role == WorkspaceRole.Editor && IsAiSeries(ctx.Chapter.Series)))
            return null;
        return IsAiSeries(ctx.Chapter.Series)
            ? "Người làm bản dịch phải là Letterer hoặc Editor của Series."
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

    public static async Task<Dictionary<Guid, string?>> PageTranslationLocksAsync(
        IPanelForgeDbContext db, Chapter chapter, IReadOnlyCollection<Guid> pageIds, CancellationToken ct)
    {
        var locks = pageIds.ToDictionary(id => id, _ => (string?)"waitingForPencil");
        if (pageIds.Count == 0 || chapter.Status is ChapterStatus.PreProduction or ChapterStatus.Archived)
            return locks;

        // Series dùng AI không có ô Pencil: dịch được khi Editor đang sửa chương, khoá khi chương AI đã nộp / bị trả (chờ "Chỉnh sửa").
        if (IsAiSeries(chapter.Series))
        {
            var open = chapter.Status != ChapterStatus.InProduction
                || (await AiImages.Common.AiChapterSubmissionRules.EvaluateAsync(db, chapter.Id, ct)).State
                    == AiImages.Common.AiChapterSubmissionState.Editing;
            return pageIds.ToDictionary(id => id, _ => open ? null : (string?)AiSubmittedLock);
        }

        var tasks = await db.StageTasks.AsNoTracking()
            .Where(t => t.ChapterId == chapter.Id && t.PageId.HasValue && pageIds.Contains(t.PageId.Value)
                && t.Status != StageTaskStatus.Cancelled)
            .ToListAsync(ct);

        // Chương cũ hoàn tất trước khi dùng TaskGrid V3 không có lịch sử duyệt theo ô.
        if (tasks.Count == 0 && chapter.Status is (ChapterStatus.ChapterApproved or ChapterStatus.HandedOffAndPublished)
            && !await db.StageTasks.AsNoTracking().AnyAsync(t => t.ChapterId == chapter.Id, ct))
            return pageIds.ToDictionary(id => id, _ => (string?)null);

        var stages = (await TaskGrid.Common.TaskGridRules.LoadStagesAsync(db, chapter.SeriesId, ct))
            .Where(s => s.IsEnabled).OrderBy(s => s.StageOrder).ToList();
        var pencil = stages.FirstOrDefault(s => s.AllowedRole == WorkspaceRole.Artist
            && string.Equals(s.Slug, "pencil", StringComparison.OrdinalIgnoreCase))
            ?? stages.FirstOrDefault(s => s.AllowedRole == WorkspaceRole.Artist);
        if (pencil is null) return locks;

        var approvedPencils = tasks.Where(t => t.PipelineStageId == pencil.Id && !t.IsInputOutdated
            && t.Status == StageTaskStatus.Approved).ToList();
        if (approvedPencils.Count == 0) return locks;
        var editors = (await SeriesRoles.UserIdsWithRoleAsync(db, chapter.Series.WorkspaceId,
            chapter.SeriesId, WorkspaceRole.Editor, ct)).ToHashSet();

        // Pencil nay luôn có cổng Editor. Pencil tự duyệt khi series còn tắt cổng (không có người duyệt) vẫn tính là đã duyệt
        // (Kiên chốt 03/12), Pencil có người duyệt thì người đó phải là Editor.
        // Bản dịch mở ngay khi Pencil được duyệt, chạy song song với Letter bản gốc (Kiên chốt 04/12).
        foreach (var task in approvedPencils.Where(t => t.ReviewerUserId is not { } reviewer || editors.Contains(reviewer)))
            locks[task.PageId!.Value] = null;

        return locks;
    }

    /// <summary>Lý do khoá bản dịch khi chương AI đã nộp hoặc bị trả, chưa bấm "Chỉnh sửa".</summary>
    public const string AiSubmittedLock = "aiSubmitted";

    public static bool IsAiSeries(PanelForge.Domain.Entities.Content.Series? series) => series is not null && series.AiImageLevel != AiImageLevel.Off;

    /// <summary>Vai trò được làm bản dịch: Letterer; series bật ảnh AI thì cả Editor (Plan 19 §6.7).</summary>
    public static bool IsTranslatorRole(WorkspaceRole? role, PanelForge.Domain.Entities.Content.Series? series)
        => role == WorkspaceRole.Letterer || (role == WorkspaceRole.Editor && IsAiSeries(series));

    public static string TranslationLockMessage(string reason) => reason == AiSubmittedLock
        ? "Chương đã nộp cho Producer; bấm \"Chỉnh sửa\" ở màn AI sinh ảnh để sửa bản dịch."
        : "Chờ Editor duyệt Pencil của trang.";

    /// <summary>
    /// Nộp bản dịch của một trang (chưa lưu): bóng gốc đủ, rẽ nhánh lớp dịch nếu chưa có, bóng dịch đủ chữ và không tràn cứng,
    /// rồi chuyển trang sang Submitted, đóng các yêu cầu sửa bóng còn mở và đưa ấn bản Draft → InReview. Người gọi kiểm quyền và khoá.
    /// </summary>
    public static async Task<Result<PageTranslationReview>> SubmitPageCoreAsync(
        IPanelForgeDbContext db, IPageRepository pages, Chapter chapter, ChapterEdition edition, Page page, Guid userId,
        IReadOnlySet<Guid> dialoguePages, CancellationToken ct)
    {
        var pageAgg = await pages.GetAsync(page.Id, ct);
        if (pageAgg is null)
            return Result<PageTranslationReview>.Failure("Không đọc được dữ liệu trang.", ResultErrorCodes.NotFound);

        if (IsMissingDialogueBalloons(pageAgg, dialoguePages.Contains(page.Id)))
            return Result<PageTranslationReview>.Failure(
                $"Kịch bản trang {page.PageNumber} có thoại nhưng chưa đặt bóng thoại gốc.", ResultErrorCodes.Conflict);

        pageAgg = await EnsurePageTranslationLayerAsync(pages, pageAgg, edition.LanguageCode, userId, ct);

        var validation = ValidatePageSubmission(pageAgg, edition.LanguageCode, chapter.Series.ReadingDirection,
            page.PageNumber, dialoguePages.Contains(page.Id), await SfxGloss.ZonesAsync(db, page.Id, ct));
        if (!validation.IsSuccess)
            return Result<PageTranslationReview>.Failure(validation.ErrorMessage!, validation.ErrorCode);

        var review = await db.PageTranslationReviews
            .FirstOrDefaultAsync(r => r.EditionId == edition.Id && r.PageId == page.Id, ct);
        if (review is null)
        {
            review = PageTranslationReview.Create(edition.Id, chapter.Id, page.Id, edition.LanguageCode);
            db.PageTranslationReviews.Add(review);
        }

        try
        {
            review.Submit(userId, TranslationLayerFingerprint(pageAgg, edition.LanguageCode),
                pageAgg.Version > 0 ? pageAgg.Version : null);
        }
        catch (InvalidOperationException ex)
        {
            return Result<PageTranslationReview>.Failure(ex.Message, ResultErrorCodes.Conflict);
        }

        // IMP-8.5: nộp lại trang = đã xử lý các bóng Editor yêu cầu sửa; giữ hàng để còn lịch sử.
        var openRequests = await db.EditionBalloonChangeRequests
            .Where(r => r.EditionId == edition.Id && r.PageId == page.Id && r.ResolvedAt == null)
            .ToListAsync(ct);
        foreach (var request in openRequests)
            request.Resolve(userId);

        if (edition.Status == EditionStatus.Draft)
            edition.SubmitTranslation(userId);

        return Result<PageTranslationReview>.Success(review);
    }

    /// <summary>
    /// Rẽ nhánh lười lớp bản dịch khi trang đủ điều kiện dịch và được ghi/nộp lần đầu.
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

        foreach (var id in pageIds)
        {
            result[id] = ComputeIsPageGate2Approved(
                chapter.Status, id, tasksByPage[id].ToList());
        }

        return result;
    }

    /// <summary>
    /// Hàm tính toán thuần trạng thái Gate 2 của một trang trong bộ nhớ.
    /// </summary>
    public static bool ComputeIsPageGate2Approved(
        ChapterStatus chapterStatus,
        Guid pageId,
        IReadOnlyList<StageTask> pageTasks)
    {
        if (chapterStatus == ChapterStatus.ChapterApproved || chapterStatus == ChapterStatus.HandedOffAndPublished)
            return true;

        if (chapterStatus != ChapterStatus.InProduction)
            return false;

        return pageTasks.Count > 0 && pageTasks.All(t => t.Status == StageTaskStatus.Approved);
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

    /// <summary>Chặn trang thiếu bóng thoại gốc, bóng dịch chưa có chữ hoặc chú thích SFX lỗi. Tràn chữ chỉ cảnh báo, không chặn nộp.</summary>
    public static Result<bool> ValidatePageSubmission(
        Page pageAgg, string language, ReadingDirection direction, int pageNumber, bool hasScriptDialogue,
        IReadOnlyList<PanelForge.Application.Features.Pages.Models.KeepOutZoneDto>? keepOutZones = null)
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
            .Where(e => e.EffectiveDisposition == TranslationDisposition.Pending
                || (e.EffectiveDisposition != TranslationDisposition.NotApplicable && string.IsNullOrWhiteSpace(e.Content)))
            .Select(e => $"Element {e.ElementId}")
            .ToList();

        if (missingBalloons.Count > 0)
            return Result<bool>.Failure(
                $"Trang {pageNumber} còn {missingBalloons.Count} bóng thoại chưa có bản dịch: {string.Join(", ", missingBalloons)}.",
                ResultErrorCodes.Conflict);

        // Tràn chữ (TEXT_OVERFLOW) chỉ cảnh báo trên UI/LayerWarnings, không chặn nộp trang dịch.
        // Plan 14 §3.4: chú thích SFX giữ gốc quá dài hoặc đè vùng cấm thì chặn nộp
        foreach (var e in activeElements.Where(e => e.Gloss is not null))
        {
            if (e.Gloss!.Length > Page.MaxGlossLength)
                return Result<bool>.Failure(
                    $"Trang {pageNumber} có chú thích SFX dài quá {Page.MaxGlossLength} ký tự: \"{e.Gloss}\".", ResultErrorCodes.Conflict);
            var box = SfxGloss.Box(e, pageAgg.HeightPx);
            var zone = keepOutZones?.FirstOrDefault(z => SfxGloss.Overlaps(box, z, pageAgg.WidthPx, pageAgg.HeightPx));
            if (zone is not null)
                return Result<bool>.Failure(
                    $"Trang {pageNumber} có chú thích SFX \"{e.Gloss}\" đè vùng cấm{(zone.Label is null ? "" : $" \"{zone.Label}\"")}. Kéo chú thích ra chỗ khác.",
                    ResultErrorCodes.Conflict);
        }

        return Result<bool>.Success(true);
    }
}

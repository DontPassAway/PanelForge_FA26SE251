using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Common;

/// <summary>
/// Luật 2 và 4 (KE_HOACH_AI_SINH_ANH mục 4, 7): Editor phải thấy bước có AI, cờ AI theo trang, dấu "AI chưa sửa". Nguồn AI của
/// version là <c>SourceAiSuggestionId</c> (thumbnail) hoặc <c>SourceAiImageDraftId</c> (nháp ảnh AI) trên AssetReference.
/// </summary>
public static class AiImageProvenanceRules
{
    /// <summary>Cờ AI của một trang: <see cref="HasAiInFinal"/> = điểm ảnh AI có thể nằm trong bản cuối; <see cref="HasUneditedAi"/> = có ảnh AI dùng nguyên chưa sửa.</summary>
    public sealed record PageAiFlags(bool HasAiInFinal, bool HasUneditedAi);

    public enum StageArtworkScope { Current, ApprovedOnly }

    /// <summary>Kết quả chọn artwork và dấu AI theo từng (trang, công đoạn vẽ) từ một nguồn duy nhất.</summary>
    public sealed record SelectedStageArtwork(
        Guid PageId,
        Guid PipelineStageId,
        string StageSlug,
        string StageName,
        int StageOrder,
        bool AiPixelsInFinal,
        IReadOnlyList<AssetReference> Artworks,
        bool HasAi,
        bool HasUneditedAi,
        bool HasAiInFinal);

    /// <summary>Trạng thái so sánh đầu vào bước trước của artwork sinh từ nháp AI với bản đã duyệt hiện hành.</summary>
    public static class ArtworkInputFreshness
    {
        public const string Current = "Current";
        public const string Outdated = "Outdated";
        public const string Unknown = "Unknown";
    }

    public enum ColorCheckResult { Monochrome, Colored, Unverifiable }

    /// <summary>
    /// Luật 2: lần nộp ở bước không cổng phải chờ Editor khi artwork đang nộp có nguồn AI, HOẶC (trang, công đoạn)
    /// từng có nháp AI đã ra ảnh (Ready/Used/Discarded có Sha256), HOẶC từng có lượt tải nháp (kể cả khi Artist khai DeclineDownloadedAi),
    /// HOẶC có khai báo giữ nền AI ở bước vẽ cuối.
    /// </summary>
    public static async Task<bool> RequiresAiReviewAsync(
        IPanelForgeDbContext db,
        Guid stageId,
        IReadOnlyCollection<Guid> pageIds,
        IReadOnlyCollection<Guid> submittedArtworkIds,
        bool keptAiBackground = false,
        CancellationToken ct = default)
    {
        if (keptAiBackground) return true;
        if (submittedArtworkIds.Count > 0 && await db.AssetReferences.AsNoTracking()
                .Where(HasAiLineage)
                .AnyAsync(r => submittedArtworkIds.Contains(r.Id), ct))
            return true;
        if (pageIds.Count == 0) return false;
        if (await db.AiImageDrafts.AsNoTracking().AnyAsync(
                d => d.PageId != null && pageIds.Contains(d.PageId.Value)
                     && (d.PipelineStageId == stageId || d.PipelineStageId == null)
                     && d.Kind != AiImageDraftKind.Bible
                     && d.Sha256 != null && d.Sha256 != ""
                     && (d.Status == AiImageDraftStatus.Ready
                         || d.Status == AiImageDraftStatus.Used
                         || d.Status == AiImageDraftStatus.Discarded), ct))
            return true;
        return await db.AiImageDraftDownloads.AsNoTracking().AnyAsync(
            d => pageIds.Contains(d.PageId) && d.PipelineStageId == stageId, ct);
    }

    /// <summary>
    /// Nhãn IPTC của ảnh vá (Patch): lần ngược chuỗi <c>BaseReferenceId</c> tới bản gốc. Gốc là ảnh AI nguyên bản (Page/Panel hoặc đề xuất)
    /// thì "trainedAlgorithmicMedia"; gặp bản vẽ tay, bản thiếu hoặc vòng lặp thì "compositeWithTrainedAlgorithmicMedia".
    /// <paramref name="selfReferenceId"/> chặn vòng lặp về chính version đang xét (null khi chưa có version, vd tải nháp).
    /// </summary>
    public static async Task<string> PatchBaseLabelAsync(IPanelForgeDbContext db, Guid? baseReferenceId, Guid? selfReferenceId, CancellationToken ct)
    {
        var visited = new HashSet<Guid>();
        if (selfReferenceId is { } self) visited.Add(self);
        var nextBaseId = baseReferenceId;
        while (nextBaseId is { } baseId && visited.Add(baseId))
        {
            var baseRef = await db.AssetReferences.AsNoTracking()
                .Where(r => r.Id == baseId)
                .Select(r => new { r.SourceAiSuggestionId, r.SourceAiImageDraftId })
                .FirstOrDefaultAsync(ct);
            if (baseRef is null) return AiContentLabel.CompositeWithTrainedAlgorithmicMedia;
            if (baseRef.SourceAiSuggestionId is not null) return AiContentLabel.TrainedAlgorithmicMedia;
            if (baseRef.SourceAiImageDraftId is not { } baseDraftId)
                return AiContentLabel.CompositeWithTrainedAlgorithmicMedia;

            var baseDraft = await db.AiImageDrafts.AsNoTracking()
                .Where(d => d.Id == baseDraftId)
                .Select(d => new { d.Kind, d.BaseReferenceId })
                .FirstOrDefaultAsync(ct);
            if (baseDraft is null) return AiContentLabel.CompositeWithTrainedAlgorithmicMedia;
            if (baseDraft.Kind is AiImageDraftKind.Page or AiImageDraftKind.Panel)
                return AiContentLabel.TrainedAlgorithmicMedia;
            if (baseDraft.Kind != AiImageDraftKind.Patch)
                return AiContentLabel.CompositeWithTrainedAlgorithmicMedia;
            nextBaseId = baseDraft.BaseReferenceId;
        }

        return AiContentLabel.CompositeWithTrainedAlgorithmicMedia;
    }

    public static ColorCheckResult CheckColor(IImageThumbnailer images, Stream stream)
    {
        var fraction = images.ColorFraction(stream);
        if (fraction is null) return ColorCheckResult.Unverifiable;
        return fraction.Value > AiImageDraftRules.MaxMonochromeColorFraction
            ? ColorCheckResult.Colored
            : ColorCheckResult.Monochrome;
    }

    /// <summary>Kiểm tra ba trạng thái: đơn sắc, có màu (vượt ngưỡng), hoặc chưa kiểm được (lỗi kho / không giải mã được).</summary>
    public static async Task<ColorCheckResult> CheckColorAsync(
        IAssetStorage storage, IImageThumbnailer images, string storageKey, CancellationToken ct)
    {
        try
        {
            var stream = await storage.OpenReadAsync(storageKey, ct);
            if (stream is null) return ColorCheckResult.Unverifiable;
            await using (stream)
                return CheckColor(images, stream);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or TimeoutException)
        {
            return ColorCheckResult.Unverifiable;
        }
    }

    /// <summary>
    /// Ảnh AI phải theo chất liệu của bước (Pencil = phác chì, Ink = nét mực). Xét các bản còn hiệu lực của trang (ảnh cả trang
    /// thay thế các ảnh panel cũ ở cùng bước): nếu là ảnh AI có màu hoặc không kiểm tra được màu từ kho thì chặn nộp.
    /// </summary>
    public static async Task<string?> ColoredAiArtworkReasonAsync(IPanelForgeDbContext db, IAssetStorage storage, IImageThumbnailer images,
        Guid stageId, IReadOnlyCollection<Guid> pageIds, CancellationToken ct)
    {
        if (pageIds.Count == 0) return null;
        var alivePanelIds = (await db.Panels.AsNoTracking()
            .Where(p => pageIds.Contains(p.PageId))
            .Select(p => p.Id)
            .ToListAsync(ct)).ToHashSet();

        var refs = (await db.AssetReferences.AsNoTracking()
                .Where(r => r.PipelineStageId == stageId && pageIds.Contains(r.PageId))
                .Select(r => new { r.PageId, r.PanelId, r.VersionNumber, r.SourceAiImageDraftId, r.AssetId })
                .ToListAsync(ct))
            .Where(r => r.PanelId is null || alivePanelIds.Contains(r.PanelId.Value));

        var latestBySlot = refs
            .GroupBy(r => (r.PageId, r.PanelId))
            .Select(g => g.MaxBy(r => r.VersionNumber)!);

        var current = latestBySlot
            .GroupBy(r => r.PageId)
            .SelectMany(pageGroup =>
            {
                var whole = pageGroup.FirstOrDefault(r => r.PanelId is null);
                return whole is not null ? [whole] : pageGroup.AsEnumerable();
            })
            .Where(r => r.SourceAiImageDraftId != null)
            .ToList();
        if (current.Count == 0) return null;

        var draftIds = current.Select(r => r.SourceAiImageDraftId!.Value).Distinct().ToList();
        // Bỏ qua nháp Patch khi kiểm màu cả trang lúc nộp vì bản nền vẽ tay (vd bút chì xanh/đỏ) ngoài vùng vá là hợp lệ;
        // an toàn vì worker đã đo màu đúng ruột ô được vá (SLOT_HAS_COLOR chặn Dùng), ảnh trong kho bất biến theo SHA-256,
        // còn bản nền AI đã qua kiểm màu khi được Dùng.
        var mono = (await db.AiImageDrafts.AsNoTracking().Where(d => draftIds.Contains(d.Id))
                .Select(d => new { d.Id, d.Kind, d.Tool, d.PromptTemplate }).ToListAsync(ct))
            .Where(d => d.Kind != AiImageDraftKind.Patch
                        && AiImageDraftRules.MustBeMonochrome(d.Kind, d.Tool, d.PromptTemplate))
            .Select(d => d.Id)
            .ToHashSet();
        if (mono.Count == 0) return null;

        var colored = new List<(Guid PageId, Guid? PanelId)>();
        var unverifiable = new List<(Guid PageId, Guid? PanelId)>();
        foreach (var r in current.Where(r => mono.Contains(r.SourceAiImageDraftId!.Value)))
        {
            var key = await db.Assets.AsNoTracking().Where(a => a.Id == r.AssetId).Select(a => a.StorageKey).FirstOrDefaultAsync(ct);
            if (key is null)
            {
                unverifiable.Add((r.PageId, r.PanelId));
                continue;
            }
            var check = await CheckColorAsync(storage, images, key, ct);
            if (check == ColorCheckResult.Colored) colored.Add((r.PageId, r.PanelId));
            else if (check == ColorCheckResult.Unverifiable) unverifiable.Add((r.PageId, r.PanelId));
        }

        if (colored.Count == 0 && unverifiable.Count == 0) return null;

        async Task<List<string>> FormatLabelsAsync(List<(Guid PageId, Guid? PanelId)> items)
        {
            var itemPageIds = items.Select(x => x.PageId).Distinct().ToList();
            var itemPanelIds = items.Where(x => x.PanelId.HasValue).Select(x => x.PanelId!.Value).Distinct().ToList();
            var pageNumbers = await db.Pages.AsNoTracking().Where(p => itemPageIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.PageNumber, ct);
            var panelNumbers = itemPanelIds.Count == 0
                ? new Dictionary<Guid, int>()
                : await db.Panels.AsNoTracking().Where(p => itemPanelIds.Contains(p.Id))
                    .ToDictionaryAsync(p => p.Id, p => p.PanelNumber, ct);
            return items
                .OrderBy(x => pageNumbers.GetValueOrDefault(x.PageId))
                .ThenBy(x => x.PanelId is null ? 0 : 1)
                .ThenBy(x => x.PanelId is { } pid ? panelNumbers.GetValueOrDefault(pid) : 0)
                .Select(x => x.PanelId is null
                    ? $"trang {pageNumbers.GetValueOrDefault(x.PageId)} (cả trang)"
                    : $"trang {pageNumbers.GetValueOrDefault(x.PageId)} khung {panelNumbers.GetValueOrDefault(x.PanelId.Value)}")
                .ToList();
        }

        if (colored.Count > 0)
        {
            var labels = await FormatLabelsAsync(colored);
            return $"Bản hiện hành của {string.Join(", ", labels)} là ảnh AI có màu, trong khi bước này chỉ nhận phác/nét không màu "
                   + "(ảnh màu đã bỏ qua các bước sản xuất). Thay bằng bản khác rồi nộp.";
        }

        var unreadableLabels = await FormatLabelsAsync(unverifiable);
        return $"Chưa kiểm tra được màu cho bản hiện hành của {string.Join(", ", unreadableLabels)} do lỗi đọc kho. Hãy thử lại sau.";
    }

    /// <summary>
    /// <see cref="AssetReference.HasAiLineage"/> dạng dịch được sang SQL: lấy nguyên từ AI, hoặc tải lên sau "Tải PNG gốc" mà không khai báo
    /// không dùng (TASK-425.27) và Editor chưa gỡ dấu (TASK-425.28). Dùng chung cho luật 2 và số liệu chờ duyệt.
    /// </summary>
    public static readonly Expression<Func<AssetReference, bool>> HasAiLineage = r =>
        r.SourceAiSuggestionId != null || r.SourceAiImageDraftId != null
        || (r.AiDownloadDraftIds.Count > 0 && !r.AiDownloadDeclined && r.AiMarkClearedAt == null);

    /// <summary>
    /// Chế độ <see cref="AiReviewMode.PassWithMark"/> (TASK-425.22): lần nộp có ảnh AI đã cho qua bước không cổng mà Editor chưa xác nhận.
    /// Chỉ tính lần nộp còn là bản hiện hành của ô đã thông qua; ô bị mở lại / làm lại thì lần nộp mới thay thế.
    /// </summary>
    public static async Task<List<StageTaskSubmission>> UnreviewedAiMarksAsync(IPanelForgeDbContext db,
        Expression<Func<StageTaskSubmission, bool>> scope, CancellationToken ct)
    {
        var marked = await db.StageTaskSubmissions.AsNoTracking().Where(scope)
            .Where(s => s.AiMarked && s.AiReviewedAt == null).ToListAsync(ct);
        if (marked.Count == 0) return marked;
        var taskIds = marked.Select(s => s.StageTaskId).Distinct().ToList();
        var current = await db.StageTasks.AsNoTracking()
            .Where(t => taskIds.Contains(t.Id) && t.Status == StageTaskStatus.Approved && t.CurrentSubmissionId != null)
            .Select(t => t.CurrentSubmissionId!.Value).ToListAsync(ct);
        return marked.Where(s => current.Contains(s.Id)).ToList();
    }

    /// <summary>
    /// PassWithMark chỉ cho qua khi còn cổng duyệt chưa thông qua phía sau (cùng trang, hoặc cấp chương) để Editor xác nhận dấu ở đó;
    /// không còn cổng nào thì giữ chờ duyệt như HoldForReview. Cùng phạm vi trang với <see cref="UnreviewedAiMarkReasonAsync"/>.
    /// ponytail: Producer bỏ cổng sau khi đã có dấu thì dấu không còn chỗ chặn; kiểm lại lúc đổi pipeline nếu cần
    /// </summary>
    public static bool HasOpenGateAhead(StageTask task, IReadOnlyList<PipelineStage> stages, IReadOnlyList<StageTask> chapterTasks)
    {
        var order = stages.FirstOrDefault(s => s.Id == task.PipelineStageId)?.StageOrder ?? int.MaxValue;
        var gatesAhead = stages.Where(s => s.IsApprovalGate && s.StageOrder > order).Select(s => s.Id).ToHashSet();
        return chapterTasks.Any(t => gatesAhead.Contains(t.PipelineStageId)
                                     && (task.PageId is null || t.PageId is null || t.PageId == task.PageId)
                                     && t.Status is not (StageTaskStatus.Approved or StageTaskStatus.Cancelled));
    }

    /// <summary>
    /// Luật 2 ở chế độ PassWithMark: ô ở bước có cổng duyệt chỉ duyệt được khi mọi dấu AI ở các bước trước của cùng trang đã được
    /// xác nhận (ô cả chương: cả chương; ô cả chương ở bước trước tính cho mọi trang). null = không vướng.
    /// </summary>
    public static async Task<string?> UnreviewedAiMarkReasonAsync(IPanelForgeDbContext db, StageTask task,
        IReadOnlyList<PipelineStage> stages, IReadOnlyList<StageTask> chapterTasks, CancellationToken ct)
    {
        if (stages.FirstOrDefault(s => s.Id == task.PipelineStageId) is not { IsApprovalGate: true } stage) return null;
        var markedTaskIds = (await UnreviewedAiMarksAsync(db, s => s.ChapterId == task.ChapterId, ct)).Select(s => s.StageTaskId).ToList();
        if (markedTaskIds.Count == 0) return null;
        var earlier = stages.Where(s => s.StageOrder < stage.StageOrder).Select(s => s.Id).ToHashSet();
        var count = chapterTasks.Count(t => markedTaskIds.Contains(t.Id) && earlier.Contains(t.PipelineStageId)
                                            && (task.PageId is null || t.PageId is null || t.PageId == task.PageId));
        return count > 0 ? $"còn {count} bản có ảnh AI đã cho qua ở bước trước, Editor cần xác nhận trước khi duyệt." : null;
    }

    /// <summary>Một panel cần hỏi "Bản này có giữ nền AI không?" khi nộp ô; câu trả lời ghi lên <see cref="AssetReferenceId"/>.</summary>
    public sealed record AiBackgroundQuestion(Guid TaskId, Guid PageId, int PageNumber, Guid PanelId, int PanelNumber, Guid AssetReferenceId);

    /// <summary>Câu hỏi còn thiếu, và các trang mà version hiện hành ở bước vẽ cuối đã khai báo giữ nền AI.</summary>
    public sealed record AiBackgroundCheck(List<AiBackgroundQuestion> Questions, HashSet<Guid> KeptPageIds);

    /// <summary>Bước vẽ cuối có "điểm ảnh vào bản cuối" (bước của Artist, không phải Letter) — nơi hỏi khai báo giữ nền AI.</summary>
    public static PipelineStage? FinalPixelStage(IEnumerable<PipelineStage> stages) =>
        stages.Where(s => s.IsEnabled && s.AiPixelsInFinal && s.AllowedRole == WorkspaceRole.Artist && s.Slug is not ("letter" or "lettering"))
            .MaxBy(s => s.StageOrder);

    /// <summary>
    /// Quy tắc nhãn AI (KE_HOACH mục 4, TASK-425.29): ô ở bước vẽ cuối, panel từng dùng ảnh "chỉ nền" AI (version mang dòng AI từ nháp
    /// BackgroundOnly ở bất kỳ bước nào, "Dùng" hoặc "Tải PNG gốc") phải khai báo giữ nền AI hay không. Không hỏi khi version hiện hành
    /// đã mang dòng AI (cờ đã bật) hoặc đã khai báo. Ô cả chương xét mọi trang.
    /// ponytail: artwork cả trang (không theo panel) thì mọi panel cùng ghi lên một version, có panel giữ nền là tính giữ
    /// </summary>
    public static async Task<AiBackgroundCheck> AiBackgroundCheckAsync(IPanelForgeDbContext db, IReadOnlyList<StageTask> tasks,
        IReadOnlyList<PipelineStage> stages, IReadOnlyList<Panel> chapterPanels, CancellationToken ct)
    {
        var final = FinalPixelStage(stages);
        var finalTasks = final is null ? [] : tasks.Where(t => t.PipelineStageId == final.Id).ToList();
        if (finalTasks.Count == 0) return new([], []);
        var chapterPageIds = chapterPanels.Select(p => p.PageId).Distinct().ToList();
        var pageIds = finalTasks.SelectMany(t => t.PageId is { } p ? [p] : chapterPageIds).Distinct().ToList();
        var refs = await db.AssetReferences.AsNoTracking().Where(r => pageIds.Contains(r.PageId)).ToListAsync(ct);

        // Phiên bản hiện hành ở bước vẽ cuối, theo (trang, panel); null = artwork cả trang
        var current = refs.Where(r => r.PipelineStageId == final!.Id).GroupBy(r => (r.PageId, r.PanelId))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.VersionNumber).First());
        var kept = current.Values.Where(r => r.AiBackgroundKept == true).Select(r => r.PageId).ToHashSet();

        var draftIds = refs.Where(r => r.HasAiLineage).SelectMany(r =>
                (r.SourceAiImageDraftId is { } d ? [d] : Array.Empty<Guid>())
                .Concat(r.AiDownloadDeclined || r.AiMarkClearedAt is not null ? [] : r.AiDownloadDraftIds))
            .Distinct().ToList();
        if (draftIds.Count == 0) return new([], kept);
        var backgroundPanels = await db.AiImageDrafts.AsNoTracking().Where(d => draftIds.Contains(d.Id) && d.BackgroundOnly)
            .Select(d => d.PanelId).Distinct().ToListAsync(ct);
        if (backgroundPanels.Count == 0) return new([], kept);

        var pageNumbers = await db.Pages.AsNoTracking().Where(p => pageIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.PageNumber, ct);
        var questions = new List<AiBackgroundQuestion>();
        foreach (var task in finalTasks)
            foreach (var panel in chapterPanels.Where(p => backgroundPanels.Contains(p.Id) && (task.PageId is null || p.PageId == task.PageId))
                         .OrderBy(p => pageNumbers.GetValueOrDefault(p.PageId)).ThenBy(p => p.PanelNumber))
            {
                var version = current.GetValueOrDefault((panel.PageId, panel.Id)) ?? current.GetValueOrDefault((panel.PageId, null));
                if (version is null || version.HasAiLineage || version.AiBackgroundKept is not null) continue;
                questions.Add(new(task.Id, panel.PageId, pageNumbers.GetValueOrDefault(panel.PageId), panel.Id, panel.PanelNumber, version.Id));
            }
        return new(questions, kept);
    }

    /// <summary>
    /// Nguồn duy nhất chọn artwork và dấu AI cho từng (trang, công đoạn vẽ) theo cùng quy tắc với <see cref="FinalArtwork"/>:
    /// bản cả trang thắng ảnh panel, không thì bản mới nhất của từng panel còn sống.
    /// Tập ứng viên theo <paramref name="scope"/>: <see cref="StageArtworkScope.Current"/> ưu tiên lần nộp đang chờ/đã duyệt của ô
    /// (chưa nộp lần nào thì lấy bản mới nhất); <see cref="StageArtworkScope.ApprovedOnly"/> chỉ xét lần nộp đã duyệt.
    /// </summary>
    public static async Task<List<SelectedStageArtwork>> SelectStageArtworksAsync(
        IPanelForgeDbContext db,
        IReadOnlyCollection<Guid> pageIds,
        StageArtworkScope scope,
        CancellationToken ct,
        DateTime? approvedAsOfUtc = null)
    {
        var ids = pageIds.Distinct().ToList();
        if (ids.Count == 0) return [];

        var refs = await db.AssetReferences.AsNoTracking()
            .Where(r => ids.Contains(r.PageId))
            .ToListAsync(ct);
        if (refs.Count == 0) return [];

        var stageIds = refs.Select(r => r.PipelineStageId).Distinct().ToList();
        var stages = db.PipelineStages is null
            ? new Dictionary<Guid, PipelineStage>()
            : await db.PipelineStages.AsNoTracking()
                .Where(s => stageIds.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, ct);

        var chapterIds = refs.Select(r => r.ChapterId).Distinct().ToList();
        var tasks = db.StageTasks is null
            ? []
            : await db.StageTasks.AsNoTracking()
                .Where(t => chapterIds.Contains(t.ChapterId) && (t.PageId == null || ids.Contains(t.PageId.Value)))
                .ToListAsync(ct);

        var taskIds = tasks.Select(t => t.Id).ToList();
        var submissionsByTask = taskIds.Count == 0 || db.StageTaskSubmissions is null
            ? new Dictionary<Guid, List<StageTaskSubmission>>()
            : (await db.StageTaskSubmissions.AsNoTracking()
                .Where(s => taskIds.Contains(s.StageTaskId))
                .ToListAsync(ct))
            .GroupBy(s => s.StageTaskId)
            .ToDictionary(g => g.Key, g => g.ToList());

        HashSet<Guid>? livePanels = approvedAsOfUtc is not null || db.Panels is null
            ? null
            : (await db.Panels.AsNoTracking()
                .Where(p => ids.Contains(p.PageId))
                .Select(p => p.Id)
                .ToListAsync(ct)).ToHashSet();

        var result = new List<SelectedStageArtwork>();
        foreach (var group in refs.GroupBy(r => (r.ChapterId, r.PageId, r.PipelineStageId)))
        {
            var (chapterId, pageId, stageId) = group.Key;
            var groupRefs = group.ToList();
            var cell = tasks
                .Where(t => t.ChapterId == chapterId && t.PipelineStageId == stageId && (t.PageId == pageId || t.PageId == null))
                .OrderBy(t => t.Status == StageTaskStatus.Cancelled ? 1 : 0)
                .ThenBy(t => t.PageId == null ? 1 : 0)
                .FirstOrDefault();
            var cellSubs = cell is not null && submissionsByTask.TryGetValue(cell.Id, out var subList) ? subList : [];

            List<AssetReference> candidates;
            if (approvedAsOfUtc is { } asOf)
            {
                var sub = cellSubs
                    .Where(s => s.Status == SubmissionStatus.Approved && (s.DecidedAt ?? s.SubmittedAt) <= asOf)
                    .OrderByDescending(s => s.AttemptNumber)
                    .FirstOrDefault();
                candidates = sub is null ? [] : groupRefs.Where(r => sub.ArtworkReferenceIds.Contains(r.Id)).ToList();
            }
            else if (scope == StageArtworkScope.ApprovedOnly)
            {
                if (cell is null)
                {
                    candidates = groupRefs;
                }
                else if (cellSubs.Count == 0)
                {
                    candidates = cell.Status == StageTaskStatus.Approved ? groupRefs : [];
                }
                else
                {
                    var sub = (cell.Status == StageTaskStatus.Approved && cell.CurrentSubmissionId is { } cur
                            ? cellSubs.FirstOrDefault(s => s.Id == cur && s.Status == SubmissionStatus.Approved)
                            : null)
                        ?? cellSubs.Where(s => s.Status == SubmissionStatus.Approved)
                            .OrderByDescending(s => s.AttemptNumber)
                            .FirstOrDefault();
                    candidates = sub is null ? [] : groupRefs.Where(r => sub.ArtworkReferenceIds.Contains(r.Id)).ToList();
                }
            }
            else
            {
                if (cellSubs.Count == 0)
                {
                    candidates = groupRefs;
                }
                else
                {
                    StageTaskSubmission? sub;
                    if (cell!.Status is StageTaskStatus.Submitted or StageTaskStatus.UnderReview)
                    {
                        sub = (cell.CurrentSubmissionId is { } cur
                                ? cellSubs.FirstOrDefault(s => s.Id == cur && s.Status == SubmissionStatus.Pending)
                                : null)
                            ?? cellSubs.Where(s => s.Status == SubmissionStatus.Pending)
                                .OrderByDescending(s => s.AttemptNumber)
                                .FirstOrDefault()
                            ?? cellSubs.Where(s => s.Status == SubmissionStatus.Approved)
                                .OrderByDescending(s => s.AttemptNumber)
                                .FirstOrDefault();
                    }
                    else if (cell.Status == StageTaskStatus.Approved)
                    {
                        sub = (cell.CurrentSubmissionId is { } cur
                                ? cellSubs.FirstOrDefault(s => s.Id == cur && s.Status == SubmissionStatus.Approved)
                                : null)
                            ?? cellSubs.Where(s => s.Status == SubmissionStatus.Approved)
                                .OrderByDescending(s => s.AttemptNumber)
                                .FirstOrDefault();
                    }
                    else
                    {
                        sub = cellSubs.Where(s => s.Status == SubmissionStatus.Approved)
                                .OrderByDescending(s => s.AttemptNumber)
                                .FirstOrDefault()
                            ?? cellSubs.Where(s => s.Status == SubmissionStatus.Pending)
                                .OrderByDescending(s => s.AttemptNumber)
                                .FirstOrDefault();
                    }
                    candidates = sub is null ? groupRefs : groupRefs.Where(r => sub.ArtworkReferenceIds.Contains(r.Id)).ToList();
                }
            }

            if (candidates.Count == 0) continue;

            var whole = candidates
                .Where(r => r.PanelId == null)
                .OrderByDescending(r => r.VersionNumber)
                .ThenByDescending(r => r.CreatedAt)
                .FirstOrDefault();
            var perPanel = candidates
                .Where(r => r.PanelId is { } pid && (livePanels is null || livePanels.Contains(pid)))
                .GroupBy(r => r.PanelId!.Value)
                .Select(g => g.OrderByDescending(r => r.VersionNumber).ThenByDescending(r => r.CreatedAt).First())
                .ToList();
            IReadOnlyList<AssetReference> chosen = whole is not null ? [whole] : perPanel;
            if (chosen.Count == 0) continue;

            stages.TryGetValue(stageId, out var stage);
            var aiPixelsInFinal = stage?.AiPixelsInFinal == true;
            var hasUneditedAi = chosen.Any(r => r.IsAiSourced);
            var hasAi = chosen.Any(r => r.HasAiLineage || (aiPixelsInFinal && r.AiBackgroundKept == true));
            var hasAiInFinal = aiPixelsInFinal && hasAi;

            result.Add(new SelectedStageArtwork(
                pageId,
                stageId,
                stage?.Slug ?? "",
                stage?.Name ?? "?",
                stage?.StageOrder ?? int.MaxValue,
                aiPixelsInFinal,
                chosen,
                hasAi,
                hasUneditedAi,
                hasAiInFinal));
        }

        return result.OrderBy(x => x.StageOrder).ThenBy(x => x.PageId).ToList();
    }

    /// <summary>
    /// Luật 4: <c>HasAiInFinal</c> chỉ xét artwork được chọn ở công đoạn có "điểm ảnh vào bản cuối" (<c>AiPixelsInFinal</c>),
    /// cộng khai báo "giữ nền AI" trên bản được chọn. <c>HasUneditedAi</c>: artwork được chọn ở một công đoạn là ảnh AI dùng nguyên.
    /// </summary>
    public static async Task<Dictionary<Guid, PageAiFlags>> PageFlagsAsync(
        IPanelForgeDbContext db, IReadOnlyCollection<Guid> pageIds, CancellationToken ct)
    {
        var distinctIds = pageIds.Distinct().ToList();
        if (distinctIds.Count == 0) return new Dictionary<Guid, PageAiFlags>();

        var selected = await SelectStageArtworksAsync(db, distinctIds, StageArtworkScope.Current, ct);
        var byPage = selected.GroupBy(x => x.PageId).ToDictionary(g => g.Key, g => g.ToList());
        return distinctIds.ToDictionary(id => id, id =>
        {
            if (!byPage.TryGetValue(id, out var items)) return new PageAiFlags(false, false);
            return new PageAiFlags(items.Any(x => x.HasAiInFinal), items.Any(x => x.HasUneditedAi));
        });
    }

    /// <summary>
    /// Tính theo lô (không N+1) trạng thái đầu vào của artwork lấy từ nháp AI có đầu vào bước trước:
    /// so <c>InputAssetReferenceId</c> và <c>InputSourceReferenceIds</c> của nháp nguồn với bản đang duyệt của bước trước.
    /// Artwork vẽ tay hoặc nháp không có đầu vào bước trước không có mặt trong kết quả (caller trả null).
    /// </summary>
    public static async Task<Dictionary<Guid, string>> ComputeInputFreshnessAsync(
        IPanelForgeDbContext db,
        IReadOnlyCollection<AssetReference> artworks,
        CancellationToken ct)
    {
        var result = new Dictionary<Guid, string>();
        var aiArtworks = artworks.Where(a => a.SourceAiImageDraftId.HasValue).ToList();
        if (aiArtworks.Count == 0 || db.AiImageDrafts is null) return result;

        var draftIds = aiArtworks.Select(a => a.SourceAiImageDraftId!.Value).Distinct().ToList();
        var drafts = await db.AiImageDrafts.AsNoTracking()
            .Where(d => draftIds.Contains(d.Id))
            .ToDictionaryAsync(d => d.Id, ct);

        var eligible = new List<(AssetReference Artwork, AiImageDraft Draft, IReadOnlyList<Guid> InputSourceIds)>();
        foreach (var artwork in aiArtworks)
        {
            if (!drafts.TryGetValue(artwork.SourceAiImageDraftId!.Value, out var draft)) continue;
            if (draft.PipelineStageId is null) continue;
            if (draft.Kind is AiImageDraftKind.Page or AiImageDraftKind.Patch)
            {
                var inputSources = AiRunHelpers.ReadGuidList(draft.InputSourceReferenceIdsJson);
                if (draft.InputAssetReferenceId is not null || inputSources.Count > 0
                    || draft.Tool is AiImageTool.LineArt or AiImageTool.FlatColor)
                {
                    eligible.Add((artwork, draft, inputSources));
                }
            }
            else if (draft.Kind == AiImageDraftKind.Panel && draft.InputAssetReferenceId is not null)
            {
                eligible.Add((artwork, draft, []));
            }
        }
        if (eligible.Count == 0) return result;

        if (db.PipelineStages is null || db.StageTasks is null || db.StageTaskSubmissions is null || db.Panels is null)
        {
            foreach (var item in eligible) result[item.Artwork.Id] = ArtworkInputFreshness.Unknown;
            return result;
        }

        var draftStageIds = eligible.Select(x => x.Draft.PipelineStageId!.Value).Distinct().ToList();
        var defIds = await db.PipelineStages.AsNoTracking()
            .Where(s => draftStageIds.Contains(s.Id))
            .Select(s => s.PipelineDefinitionId)
            .Distinct()
            .ToListAsync(ct);
        var pipelineStages = defIds.Count == 0
            ? []
            : await db.PipelineStages.AsNoTracking()
                .Where(s => defIds.Contains(s.PipelineDefinitionId))
                .ToListAsync(ct);
        var stagesByDef = pipelineStages.GroupBy(s => s.PipelineDefinitionId).ToDictionary(g => g.Key, g => g.ToList());
        var stageById = pipelineStages.ToDictionary(s => s.Id);

        var priorStageByStage = new Dictionary<Guid, Guid?>();
        foreach (var stageId in draftStageIds)
        {
            if (!stageById.TryGetValue(stageId, out var stage)
                || !stagesByDef.TryGetValue(stage.PipelineDefinitionId, out var pipeline))
            {
                priorStageByStage[stageId] = null;
                continue;
            }
            var priors = StageDependencies.DirectPrerequisites(stage, pipeline)
                .Where(s => s.AllowedRole == WorkspaceRole.Artist)
                .ToList();
            priorStageByStage[stageId] = priors is [var prior] ? prior.Id : null;
        }

        var priorStageIds = priorStageByStage.Values.Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
        var chapterIds = eligible.Select(x => x.Artwork.ChapterId).Distinct().ToList();
        var pageIds = eligible.Select(x => x.Artwork.PageId).Distinct().ToList();

        var priorCells = priorStageIds.Count == 0
            ? []
            : await db.StageTasks.AsNoTracking()
                .Where(t => chapterIds.Contains(t.ChapterId)
                            && priorStageIds.Contains(t.PipelineStageId)
                            && (t.PageId == null || pageIds.Contains(t.PageId.Value)))
                .Select(t => new { t.Id, t.ChapterId, t.PipelineStageId, t.PageId, t.Status, t.IsInputOutdated, t.CurrentSubmissionId })
                .ToListAsync(ct);

        var approvedSubIds = priorCells
            .Where(t => t.Status == StageTaskStatus.Approved && !t.IsInputOutdated && t.CurrentSubmissionId.HasValue)
            .Select(t => t.CurrentSubmissionId!.Value)
            .Distinct()
            .ToList();

        var approvedSubmissions = approvedSubIds.Count == 0
            ? new Dictionary<Guid, StageTaskSubmission>()
            : await db.StageTaskSubmissions.AsNoTracking()
                .Where(s => approvedSubIds.Contains(s.Id) && s.Status == SubmissionStatus.Approved)
                .ToDictionaryAsync(s => s.Id, ct);

        var priorRefIds = approvedSubmissions.Values.SelectMany(s => s.ArtworkReferenceIds).Distinct().ToList();
        var priorRefs = priorRefIds.Count == 0 || priorStageIds.Count == 0
            ? []
            : await db.AssetReferences.AsNoTracking()
                .Where(r => priorRefIds.Contains(r.Id)
                            && chapterIds.Contains(r.ChapterId)
                            && pageIds.Contains(r.PageId)
                            && priorStageIds.Contains(r.PipelineStageId))
                .ToListAsync(ct);
        var priorRefsById = priorRefs.ToDictionary(r => r.Id);

        var orderedPanelsByPage = (await db.Panels.AsNoTracking()
                .Where(p => pageIds.Contains(p.PageId) && !p.IsDeleted)
                .OrderBy(p => p.ReadingOrder)
                .Select(p => new { p.Id, p.PageId })
                .ToListAsync(ct))
            .GroupBy(p => p.PageId)
            .ToDictionary(g => g.Key, g => g.Select(p => p.Id).ToList());

        foreach (var (artwork, draft, inputSourceIds) in eligible)
        {
            if (!priorStageByStage.TryGetValue(draft.PipelineStageId!.Value, out var priorStageIdOrNull)
                || priorStageIdOrNull is not { } priorStageId)
            {
                result[artwork.Id] = ArtworkInputFreshness.Unknown;
                continue;
            }

            var cell = priorCells
                .Where(t => t.ChapterId == artwork.ChapterId
                            && t.PipelineStageId == priorStageId
                            && (t.PageId == artwork.PageId || t.PageId == null))
                .OrderBy(t => t.PageId == null ? 1 : 0)
                .FirstOrDefault();

            if (cell is not { Status: StageTaskStatus.Approved, IsInputOutdated: false, CurrentSubmissionId: { } subId }
                || !approvedSubmissions.TryGetValue(subId, out var submission)
                || submission.StageTaskId != cell.Id
                || submission.ChapterId != artwork.ChapterId
                || submission.ArtworkReferenceIds.Count == 0)
            {
                result[artwork.Id] = ArtworkInputFreshness.Unknown;
                continue;
            }

            var pageStageRefs = submission.ArtworkReferenceIds
                .Select(id => priorRefsById.GetValueOrDefault(id))
                .Where(r => r is not null && r.ChapterId == artwork.ChapterId && r.PageId == artwork.PageId && r.PipelineStageId == priorStageId)
                .Cast<AssetReference>()
                .ToList();

            var wholes = pageStageRefs.Where(r => r.PanelId == null).ToList();
            if (wholes.Count > 1)
            {
                result[artwork.Id] = ArtworkInputFreshness.Unknown;
                continue;
            }

            if (draft.Kind is AiImageDraftKind.Page or AiImageDraftKind.Patch)
            {
                ApprovedPriorPageInput priorInput;
                if (wholes.Count == 1)
                {
                    priorInput = new ApprovedPriorPageInput(wholes[0].Id, [wholes[0].Id], null);
                }
                else
                {
                    var livePanels = orderedPanelsByPage.GetValueOrDefault(artwork.PageId) ?? [];
                    var byPanel = pageStageRefs
                        .Where(r => r.PanelId.HasValue)
                        .GroupBy(r => r.PanelId!.Value)
                        .ToDictionary(g => g.Key, g => g.MaxBy(r => r.VersionNumber)!.Id);
                    if (livePanels.Count == 0 || !livePanels.All(byPanel.ContainsKey))
                    {
                        result[artwork.Id] = ArtworkInputFreshness.Unknown;
                        continue;
                    }
                    priorInput = new ApprovedPriorPageInput(null, livePanels.Select(id => byPanel[id]).ToList(), null);
                }

                var matches = priorInput.ReferenceId == draft.InputAssetReferenceId
                    && priorInput.SourceReferenceIds.SequenceEqual(inputSourceIds);
                result[artwork.Id] = matches ? ArtworkInputFreshness.Current : ArtworkInputFreshness.Outdated;
            }
            else
            {
                var panelId = draft.PanelId ?? artwork.PanelId;
                if (panelId is null)
                {
                    result[artwork.Id] = ArtworkInputFreshness.Unknown;
                    continue;
                }

                Guid? priorRefId;
                if (wholes.Count == 1)
                {
                    priorRefId = wholes[0].Id;
                }
                else
                {
                    var livePanels = orderedPanelsByPage.GetValueOrDefault(artwork.PageId) ?? [];
                    if (!livePanels.Contains(panelId.Value))
                    {
                        result[artwork.Id] = ArtworkInputFreshness.Unknown;
                        continue;
                    }
                    priorRefId = pageStageRefs
                        .Where(r => r.PanelId == panelId.Value)
                        .MaxBy(r => r.VersionNumber)?.Id;
                }

                result[artwork.Id] = priorRefId is null
                    ? ArtworkInputFreshness.Unknown
                    : priorRefId == draft.InputAssetReferenceId
                        ? ArtworkInputFreshness.Current
                        : ArtworkInputFreshness.Outdated;
            }
        }

        return result;
    }

    /// <summary>
    /// Suy các công đoạn có AI cho snapshot cũ chưa lưu <see cref="SnapshotManifest.AiStages"/>:
    /// lấy lần nộp Approved mới nhất có thời điểm quyết định (hoặc nộp) ≤ <paramref name="snapshotCreatedAtUtc"/>,
    /// gộp thêm dấu AI của chính artwork ghi trong manifest. Trả null nếu chưa có dữ liệu lần nộp lẫn dấu AI (không rõ).
    /// </summary>
    public static async Task<List<SnapshotAiStage>?> ResolveLegacySnapshotAiStagesAsync(
        IPanelForgeDbContext db,
        SnapshotManifest manifest,
        DateTime snapshotCreatedAtUtc,
        CancellationToken ct)
    {
        var manifestPageIds = manifest.Pages.Select(p => p.PageId).Distinct().ToList();
        var fromSubs = manifestPageIds.Count == 0
            ? []
            : await SelectStageArtworksAsync(db, manifestPageIds, StageArtworkScope.ApprovedOnly, ct,
                approvedAsOfUtc: snapshotCreatedAtUtc);

        var aiByStage = fromSubs
            .Where(x => x.HasAi)
            .GroupBy(x => x.PipelineStageId)
            .ToDictionary(g => g.Key, g => (g.First().StageSlug, g.First().StageName, g.First().StageOrder));

        var manifestRefIds = manifest.Pages
            .SelectMany(p => p.ArtworkReferenceId is { } whole
                ? [whole]
                : p.PanelArtworks?.Select(a => a.ArtworkReferenceId) ?? [])
            .Distinct()
            .ToList();

        if (manifestRefIds.Count > 0)
        {
            var manifestRefs = await db.AssetReferences.AsNoTracking()
                .Where(r => manifestRefIds.Contains(r.Id))
                .ToListAsync(ct);
            var stageIds = manifestRefs.Select(r => r.PipelineStageId).Distinct().ToList();
            var stages = stageIds.Count == 0 || db.PipelineStages is null
                ? new Dictionary<Guid, PipelineStage>()
                : await db.PipelineStages.AsNoTracking()
                    .Where(s => stageIds.Contains(s.Id))
                    .ToDictionaryAsync(s => s.Id, ct);

            foreach (var r in manifestRefs)
            {
                if (!stages.TryGetValue(r.PipelineStageId, out var stage)) continue;
                var hasAi = r.HasAiLineage || (stage.AiPixelsInFinal && r.AiBackgroundKept == true);
                if (hasAi && !aiByStage.ContainsKey(stage.Id))
                    aiByStage[stage.Id] = (stage.Slug, stage.Name, stage.StageOrder);
            }
        }

        if (aiByStage.Count > 0)
        {
            return aiByStage.Values
                .OrderBy(x => x.StageOrder)
                .Select(x => new SnapshotAiStage(x.StageSlug, x.StageName))
                .ToList();
        }

        return fromSubs.Count > 0 ? [] : null;
    }
}

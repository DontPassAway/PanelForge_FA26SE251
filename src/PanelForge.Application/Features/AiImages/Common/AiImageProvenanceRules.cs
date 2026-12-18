using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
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
                     && d.PipelineStageId == stageId
                     && d.Kind != AiImageDraftKind.Bible
                     && d.Sha256 != null && d.Sha256 != ""
                     && (d.Status == AiImageDraftStatus.Ready
                         || d.Status == AiImageDraftStatus.Used
                         || d.Status == AiImageDraftStatus.Discarded), ct))
            return true;
        return await db.AiImageDraftDownloads.AsNoTracking().AnyAsync(
            d => pageIds.Contains(d.PageId) && d.PipelineStageId == stageId, ct);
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
    /// Luật 4: <c>HasAiInFinal</c> chỉ tính các bước Producer đánh dấu "điểm ảnh vào bản cuối" (AiPixelsInFinal, vd Ink/Color),
    /// nên nháp bố cục AI ở Pencil mà Artist vẽ lại không gắn cờ; cộng khai báo "giữ nền AI" trên version hiện hành (TASK-425.29). <c>HasUneditedAi</c>: version hiện hành của một (khung, bước)
    /// là ảnh AI dùng nguyên, ở bất kỳ bước nào.
    /// </summary>
    public static async Task<Dictionary<Guid, PageAiFlags>> PageFlagsAsync(
        IPanelForgeDbContext db, IReadOnlyCollection<Guid> pageIds, CancellationToken ct)
    {
        var refs = await db.AssetReferences.AsNoTracking().Where(r => pageIds.Contains(r.PageId))
            .Select(r => new
            {
                r.PageId, r.PanelId, r.PipelineStageId, r.VersionNumber,
                // Dùng nguyên ảnh AI ("AI chưa sửa" nếu là version hiện hành)
                Unedited = r.SourceAiSuggestionId != null || r.SourceAiImageDraftId != null,
                // Dòng AI: thêm bản tải lên sau khi "Tải PNG gốc" mà không khai báo không dùng (TASK-425.27), Editor chưa gỡ dấu (TASK-425.28)
                Ai = r.SourceAiSuggestionId != null || r.SourceAiImageDraftId != null
                     || (r.AiDownloadDraftIds.Count > 0 && !r.AiDownloadDeclined && r.AiMarkClearedAt == null),
                // Khai báo "giữ nền AI" (TASK-425.29): chỉ tính khi là version hiện hành
                Kept = r.AiBackgroundKept == true
            }).ToListAsync(ct);
        var aiStageIds = refs.Where(r => r.Ai || r.Kept).Select(r => r.PipelineStageId).Distinct().ToList();
        var finalStages = aiStageIds.Count == 0 ? []
            : await db.PipelineStages.AsNoTracking().Where(s => aiStageIds.Contains(s.Id) && s.AiPixelsInFinal)
                .Select(s => s.Id).ToListAsync(ct);

        return pageIds.Distinct().ToDictionary(id => id, id =>
        {
            var mine = refs.Where(r => r.PageId == id).ToList();
            var current = mine.GroupBy(r => (r.PanelId, r.PipelineStageId)).Select(g => g.OrderByDescending(r => r.VersionNumber).First()).ToList();
            var aiInFinal = mine.Any(r => r.Ai && finalStages.Contains(r.PipelineStageId))
                            || current.Any(r => r.Kept && finalStages.Contains(r.PipelineStageId));
            var unedited = current.Any(r => r.Unedited);
            return new PageAiFlags(aiInFinal, unedited);
        });
    }
}

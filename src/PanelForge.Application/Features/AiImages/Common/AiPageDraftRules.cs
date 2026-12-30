using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.SeriesPipeline.Common;
using PanelForge.Application.Features.StudioResources.Common;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using SeriesEntity = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.Application.Features.AiImages.Common;

internal sealed record PageTarget(Chapter Chapter, SeriesEntity Series, Page Page, PipelineStage Stage);
internal sealed record PageEvaluation(PageTarget Target, AiImageTool Tool, PageGeometry? Geometry, ApprovedPriorPageInput? Input,
    AiPageContent Content, AiImageModelChoice? Model, AiPageEstimateDto Estimate, string? Instruction,
    AiPageContent? PromptContent = null, Guid? BaseReferenceId = null, Guid? PatchPanelId = null, ChangeRequest? ChangeRequest = null);

internal static class AiPageDraftRules
{
    internal static readonly IReadOnlyList<StageTaskStatus> CreateStates =
        [StageTaskStatus.InProgress, StageTaskStatus.ReworkRequired];
    internal static readonly IReadOnlyList<StageTaskStatus> UseStates =
        [StageTaskStatus.InProgress, StageTaskStatus.ReworkRequired, StageTaskStatus.Submitted];

    public static async Task<PageTarget?> TargetAsync(IPanelForgeDbContext db, Guid chapterId, Guid pageId, Guid stageId, CancellationToken ct)
    {
        var page = await db.Pages.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pageId && p.ChapterId == chapterId, ct);
        if (page == null) return null;
        var chapter = await db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == chapterId, ct);
        if (chapter == null) return null;
        var series = await db.Series.AsNoTracking().FirstOrDefaultAsync(s => s.Id == chapter.SeriesId, ct);
        if (series == null) return null;
        var stage = (await TaskGridRules.LoadStagesAsync(db, series.Id, ct)).FirstOrDefault(s => s.Id == stageId && s.IsEnabled
            && (series.PipelineDefinitionId == null || s.PipelineDefinitionId == series.PipelineDefinitionId));
        return stage == null ? null : new(chapter, series, page, stage);
    }

    public static async Task<AiPageBlock?> AssignmentAsync(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth,
        Chapter chapter, Guid workspaceId, Guid stageId, Guid pageId, Guid userId,
        IReadOnlyCollection<StageTaskStatus> allowed, CancellationToken ct)
    {
        var forbidden = new AiPageBlock(ResultErrorCodes.Forbidden, "Chỉ Artist được giao trang và công đoạn này mới được sinh ảnh.");
        if (!await auth.HasSeriesRoleAsync(userId, chapter.SeriesId, [WorkspaceRole.Artist], ct)) return forbidden;
        var cell = await (from t in db.StageTasks.AsNoTracking()
                          join l in db.StageTaskLots.AsNoTracking() on t.LotId equals l.Id
                          where t.ChapterId == chapter.Id && t.PageId == pageId && t.PipelineStageId == stageId
                                && t.SeriesId == chapter.SeriesId && t.Status != StageTaskStatus.Cancelled && l.AssigneeUserId == userId
                                && l.ChapterId == chapter.Id && l.SeriesId == chapter.SeriesId && l.PipelineStageId == stageId
                          select new { t.Status }).FirstOrDefaultAsync(ct);
        if (cell == null) return forbidden;
        if (cell.Status == StageTaskStatus.Submitted && !allowed.Contains(cell.Status))
            return new(ResultErrorCodes.Conflict, "Ô đang chờ duyệt.");
        if (!allowed.Contains(cell.Status))
            return new(ResultErrorCodes.Conflict, "Ô chưa bắt đầu hoặc đã kết thúc.");
        return await ArtworkWriteRules.DeniedReasonAsync(db, chapter, workspaceId, stageId, pageId, null, userId, ct) is { } reason
            ? new(ResultErrorCodes.Forbidden, reason) : null;
    }

    public const int PatchExtraTriesPerReworkRound = 2;

    public static int TriesLimit(AiImageDraftKind kind, int baseTriesLimit, int reworkRound) =>
        kind == AiImageDraftKind.Patch
            ? baseTriesLimit + PatchExtraTriesPerReworkRound * Math.Max(0, reworkRound)
            : baseTriesLimit;

    public static Task<int> CountTriesAsync(IPanelForgeDbContext db, Guid pageId, Guid stageId, CancellationToken ct) =>
        db.AiImageDrafts.CountAsync(d => d.PageId == pageId && d.PipelineStageId == stageId && d.CountsTowardTryLimit
            && (d.Kind == AiImageDraftKind.Page || d.Kind == AiImageDraftKind.Patch), ct);

    public static async Task<(Domain.Entities.Assets.AssetReference? Base, string? Reason)> ResolvePatchBaseAsync(
        IPanelForgeDbContext db, Guid pageId, Guid stageId, IReadOnlyCollection<Guid> livePanelIds, CancellationToken ct)
    {
        var whole = await db.AssetReferences.AsNoTracking()
            .Where(r => r.PageId == pageId && r.PipelineStageId == stageId && r.PanelId == null)
            .OrderByDescending(r => r.VersionNumber)
            .FirstOrDefaultAsync(ct);
        if (whole is null)
            return (null, "Chưa có bản ảnh cả trang ở công đoạn này. Cần bản cả trang mới nhất để vá khung bằng AI.");
        if (livePanelIds.Count > 0 && await db.AssetReferences.AsNoTracking().AnyAsync(
                r => r.PageId == pageId && r.PipelineStageId == stageId && r.PanelId != null
                     && livePanelIds.Contains(r.PanelId.Value) && r.CreatedAt > whole.CreatedAt, ct))
            return (null, "Trang đang có ảnh từng khung mới hơn bản cả trang. Cần bản cả trang mới nhất để vá khung bằng AI.");
        return (whole, null);
    }

    private static string NormalizeBlockedText(string value)
    {
        var sb = new StringBuilder(value.Length);
        Span<char> buf = stackalloc char[2];
        foreach (var rune in value.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format) continue;
            sb.Append(buf[..rune.EncodeToUtf16(buf)]);
        }
        return Regex.Replace(sb.ToString().Normalize(), @"\s+", " ").Trim();
    }

    public static string[] BlockedTerms(IEnumerable<string> terms, params string?[] fields)
    {
        var inputs = fields.OfType<string>().Select(NormalizeBlockedText).Where(s => s.Length > 0).ToList();
        if (inputs.Count == 0) return [];
        var matched = new List<string>();
        foreach (var term in terms)
        {
            var normalized = NormalizeBlockedText(term);
            if (normalized.Length == 0) continue;
            var pattern = @"(?<![\p{L}\p{N}])" + Regex.Escape(normalized) + @"(?![\p{L}\p{N}])";
            if (inputs.Any(input => Regex.IsMatch(input, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))
                matched.Add(term);
        }
        return matched.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static async Task<Result<AiImageModelChoice>> ChooseAsync(IPanelForgeDbContext db, IAiKeyProtector keys,
        SeriesEntity series, CancellationToken ct)
    {
        var route = await AiRoutes.ResolveAsync(db, keys, AiCapability.Image, ct);
        return route.IsSuccess ? AiImageModels.Choose(route.Value!, series)
            : Result<AiImageModelChoice>.Failure(route.ErrorMessage!, route.ErrorCode);
    }

    public static async Task<Result<PageEvaluation>> EvaluateAsync(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth,
        IAiKeyProtector keys, AiAgentSettings settings, Guid chapterId, Guid pageId, Guid stageId, Guid userId,
        AiImageDraftKind kind, string? instruction, Guid? parentId, IAssetStorage? storage, CancellationToken ct)
    {
        var target = await TargetAsync(db, chapterId, pageId, stageId, ct);
        if (target == null) return Result<PageEvaluation>.Failure("Không tìm thấy trang hoặc công đoạn.", ResultErrorCodes.NotFound);
        var (chapter, series, _, stage) = target;
        var errors = new List<AiPageBlock>();
        if (parentId.HasValue)
        {
            var parent = await db.AiImageDrafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == parentId && d.Kind == AiImageDraftKind.Page
                && d.SeriesId == series.Id && d.ChapterId == chapterId && d.PageId == pageId && d.PipelineStageId == stageId, ct);
            if (parent == null) return Result<PageEvaluation>.Failure("Không tìm thấy nháp gốc.", ResultErrorCodes.NotFound);
            if (!parent.IsFinished) errors.Add(new(ResultErrorCodes.Conflict, "Nháp gốc còn đang chạy."));
            if (instruction is null) instruction = parent.Instruction;
        }
        var denied = await AssignmentAsync(db, auth, chapter, series.WorkspaceId, stageId, pageId, userId, CreateStates, ct);
        if (denied?.Code == ResultErrorCodes.Forbidden) return Result<PageEvaluation>.Failure(denied.Message, denied.Code);
        if (denied != null) errors.Insert(0, denied);
        var tool = AiImageStageRules.ToolForStage(stage.Slug);
        if (tool == AiImageTool.None || kind != AiImageDraftKind.Page)
            return Result<PageEvaluation>.Failure(kind != AiImageDraftKind.Page ? "Chưa hỗ trợ loại nháp này."
                : "Chỉ hỗ trợ Pencil, Ink và Color.", ResultErrorCodes.Validation);

        return await EvaluateCoreAsync(db, keys, settings, target, tool, AiImageDraftKind.Page, 0,
            userId, instruction, storage, errors, null, null, ct);
    }

    public static async Task<Result<PageEvaluation>> EvaluatePatchAsync(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth,
        IAiKeyProtector keys, AiAgentSettings settings, Guid chapterId, Guid pageId, Guid changeRequestId, Guid panelId,
        Guid userId, Guid? expectedStageId, string? instruction, Guid? parentId, IAssetStorage? storage, CancellationToken ct)
    {
        var page = await db.Pages.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pageId && p.ChapterId == chapterId, ct);
        if (page == null) return Result<PageEvaluation>.Failure("Không tìm thấy trang.", ResultErrorCodes.NotFound);
        var chapter = await db.Chapters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == chapterId, ct);
        if (chapter == null) return Result<PageEvaluation>.Failure("Không tìm thấy chương.", ResultErrorCodes.NotFound);
        var series = await db.Series.AsNoTracking().FirstOrDefaultAsync(s => s.Id == chapter.SeriesId, ct);
        if (series == null) return Result<PageEvaluation>.Failure("Không tìm thấy bộ truyện.", ResultErrorCodes.NotFound);
        if (!await db.Panels.AsNoTracking().AnyAsync(p => p.Id == panelId && p.PageId == pageId, ct))
            return Result<PageEvaluation>.Failure("Không tìm thấy khung tranh trong trang.", ResultErrorCodes.NotFound);

        var cr = await db.ChangeRequests.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == changeRequestId && c.ChapterId == chapterId, ct);
        if (cr?.StageTaskId is not { } taskId)
            return Result<PageEvaluation>.Failure("Không tìm thấy yêu cầu sửa trong chương này.", ResultErrorCodes.NotFound);

        var cell = await db.StageTasks.AsNoTracking().FirstOrDefaultAsync(t =>
            t.Id == taskId && t.ChapterId == chapterId && t.PageId == pageId
            && t.SeriesId == series.Id && t.Status != StageTaskStatus.Cancelled, ct);
        if (cell == null)
            return Result<PageEvaluation>.Failure("Yêu cầu sửa không thuộc trang này.", ResultErrorCodes.NotFound);
        if (expectedStageId is { } sid && sid != Guid.Empty && cell.PipelineStageId != sid)
            return Result<PageEvaluation>.Failure("Yêu cầu sửa không thuộc công đoạn đã chọn.", ResultErrorCodes.NotFound);

        var stage = (await TaskGridRules.LoadStagesAsync(db, series.Id, ct)).FirstOrDefault(s => s.Id == cell.PipelineStageId && s.IsEnabled
            && (series.PipelineDefinitionId == null || s.PipelineDefinitionId == series.PipelineDefinitionId));
        if (stage == null)
            return Result<PageEvaluation>.Failure("Không tìm thấy công đoạn hợp lệ của bộ truyện.", ResultErrorCodes.NotFound);

        var errors = new List<AiPageBlock>();
        if (parentId.HasValue)
        {
            var parent = await db.AiImageDrafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == parentId && d.Kind == AiImageDraftKind.Patch
                && d.SeriesId == series.Id && d.ChapterId == chapterId && d.PageId == pageId
                && d.PipelineStageId == stage.Id && d.PatchPanelId == panelId, ct);
            if (parent == null) return Result<PageEvaluation>.Failure("Không tìm thấy nháp gốc.", ResultErrorCodes.NotFound);
            if (!parent.IsFinished) errors.Add(new(ResultErrorCodes.Conflict, "Nháp gốc còn đang chạy."));
            if (instruction is null) instruction = parent.Instruction;
        }

        var denied = await AssignmentAsync(db, auth, chapter, series.WorkspaceId, stage.Id, pageId, userId, CreateStates, ct);
        if (denied?.Code == ResultErrorCodes.Forbidden) return Result<PageEvaluation>.Failure(denied.Message, denied.Code);
        if (denied != null) errors.Insert(0, denied);

        var tool = AiImageStageRules.ToolForStage(stage.Slug);
        if (tool == AiImageTool.None)
            return Result<PageEvaluation>.Failure("Chỉ hỗ trợ Pencil, Ink và Color.", ResultErrorCodes.Validation);
        if (cr.Layer != ChangeRequestLayer.Artwork)
            return Result<PageEvaluation>.Failure("Chỉ vá ảnh cho yêu cầu sửa lớp Artwork.", ResultErrorCodes.Validation);
        if (cr.PanelId != panelId)
            return Result<PageEvaluation>.Failure("Yêu cầu sửa không thuộc khung tranh này.", ResultErrorCodes.Validation);

        if (cr.Status != ChangeRequestStatus.Open)
            errors.Add(new(ResultErrorCodes.PatchChangeRequestClosed, "Yêu cầu sửa không còn mở.", [panelId]));

        return await EvaluateCoreAsync(db, keys, settings, new(chapter, series, page, stage), tool, AiImageDraftKind.Patch,
            cell.ReworkRound, userId, instruction, storage, errors, panelId, cr, ct);
    }

    private static async Task<Result<PageEvaluation>> EvaluateCoreAsync(
        IPanelForgeDbContext db, IAiKeyProtector keys, AiAgentSettings settings,
        PageTarget target, AiImageTool tool, AiImageDraftKind kind, int reworkRound,
        Guid userId, string? instruction, IAssetStorage? storage, List<AiPageBlock> errors,
        Guid? patchPanelId, ChangeRequest? changeRequest, CancellationToken ct)
    {
        var (chapter, series, page, stage) = target;
        var workspaceId = series.WorkspaceId;
        if (!chapter.IsContentEditable || chapter.Status == ChapterStatus.PreProduction)
            errors.Add(new(ResultErrorCodes.Conflict, "Chương chưa sản xuất hoặc đã khoá."));

        var model = await ChooseAsync(db, keys, series, ct);
        var caps = model.IsSuccess ? AiImageModels.Capabilities(model.Value!) : null;
        var panels = await db.Panels.AsNoTracking().Where(p => p.PageId == page.Id).ToListAsync(ct);
        var geometry = PageGeometry.Read(page.WidthPx, page.HeightPx, panels, caps?.Canvases ?? []);
        if (!geometry.IsSuccess && (caps != null || geometry.ErrorCode != "PAGE_ASPECT_UNSUPPORTED"))
            errors.Add(new(geometry.ErrorCode!, geometry.ErrorMessage!, geometry.ErrorDetails as Guid[]));

        Guid? baseReferenceId = null;
        if (kind == AiImageDraftKind.Patch)
        {
            var (baseRef, baseReason) = await ResolvePatchBaseAsync(db, page.Id, stage.Id, panels.Select(p => p.Id).ToList(), ct);
            if (baseReason is not null)
                errors.Add(new(ResultErrorCodes.PatchBaseRequired, baseReason, [patchPanelId!.Value]));
            else
                baseReferenceId = baseRef!.Id;
        }

        var tries = await CountTriesAsync(db, page.Id, stage.Id, ct);
        var triesLimit = TriesLimit(kind, series.AiTriesPerPageStage, reworkRound);
        if (tries >= triesLimit)
            errors.Add(new(ResultErrorCodes.AiTriesExhausted,
                kind == AiImageDraftKind.Patch ? "Đã hết lượt vá khung cho trang ở công đoạn này." : "Đã hết lượt sinh nháp cho trang ở công đoạn này."));
        var pending = db.AiImageDrafts.AsNoTracking().Where(d => d.Status == AiImageDraftStatus.Queued || d.Status == AiImageDraftStatus.Running);
        if (await pending.AnyAsync(d => d.PageId == page.Id && d.PipelineStageId == stage.Id && d.Kind == kind, ct))
            errors.Add(new(ResultErrorCodes.Conflict,
                kind == AiImageDraftKind.Patch ? "Trang đang có nháp vá chờ hoặc đang sinh ở công đoạn này." : "Trang đang có nháp chờ hoặc đang sinh ở công đoạn này."));

        ApprovedPriorPageInput? prior = null;
        if (tool is AiImageTool.LineArt or AiImageTool.FlatColor)
        {
            prior = await AiImageDraftRules.ResolveApprovedPriorPageInputAsync(db, chapter.Id, page.Id, stage.Id, ct);
            if (prior.Reason != null) errors.Add(new(ResultErrorCodes.Conflict, prior.Reason));
        }
        var content = await AiPageContent.LoadAsync(db, series.Id, chapter.Id, panels, ct);
        var promptContent = kind == AiImageDraftKind.Patch && patchPanelId is { } pid && content.Scenes.Any(s => s.PanelId == pid)
            ? content.ForPanel(pid)
            : content;
        var sheetLimit = kind == AiImageDraftKind.Patch ? caps?.PatchSheetLimit : caps?.PageSheetLimit(tool);
        await CheckSheetsAsync(db, storage, series.Id, promptContent.Sheets, sheetLimit, errors, ct);

        if (!series.AiEnabled) errors.Add(new(ResultErrorCodes.AiDisabled, "AI đang tắt cho bộ truyện."));
        if (series.AiImageLevel != AiImageLevel.DraftPerStep)
            errors.Add(new(ResultErrorCodes.AiDisabled, "Cần bật chế độ nháp theo công đoạn."));
        if (!settings.IsImageToolEnabled(tool)) errors.Add(new(ResultErrorCodes.AiDisabled, "Công cụ sinh ảnh đang tắt."));
        if (!model.IsSuccess) errors.Add(new(model.ErrorCode!, model.ErrorMessage!));
        if (await pending.CountAsync(d => d.RequestedByUserId == userId, ct) >= AiImageDraftRules.MaxQueuedPerUser)
            errors.Add(new(ResultErrorCodes.AiQuotaExceeded, "Hàng đợi cá nhân đã đầy."));
        if (await pending.CountAsync(d => d.SeriesId == series.Id, ct) >= AiImageDraftRules.MaxQueuedPerSeries)
            errors.Add(new(ResultErrorCodes.AiQuotaExceeded, "Hàng đợi bộ truyện đã đầy."));

        var config = await db.WorkspaceAiConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.WorkspaceId == workspaceId, ct);
        if (instruction?.Length > CopilotRules.MaxInstructionLength)
            errors.Add(new(ResultErrorCodes.Validation, $"Yêu cầu tối đa {CopilotRules.MaxInstructionLength} ký tự."));
        var terms = kind == AiImageDraftKind.Patch
            ? BlockedTerms(config?.ImageBlockedTerms ?? [], changeRequest?.Description,
                AiPageContent.CleanPatchFeedback(changeRequest?.Description),
                instruction, AiPageContent.CleanPatchFeedback(instruction))
            : BlockedTerms(config?.ImageBlockedTerms ?? [], instruction, AiPageContent.Clean(instruction));
        if (terms.Length > 0) errors.Add(new(ResultErrorCodes.AiBlockedTerms,
            kind == AiImageDraftKind.Patch ? "Góp ý hoặc lời dặn chứa từ bị cấm." : "Lời dặn chứa từ bị cấm.", Terms: terms));
        var template = kind == AiImageDraftKind.Patch ? AiPageContent.PatchTemplateFor(tool) : AiPageContent.TemplateFor(tool);
        var (estimated, reserved) = model.IsSuccess
            ? await AiImageModels.EstimateAsync(db, workspaceId, model.Value!, AiImageModels.Feature(template), ct)
            : (0L, 0L);
        var remaining = config?.RemainingTokens(DateTime.UtcNow);
        if (config == null) errors.Add(new(ResultErrorCodes.AiDisabled, "Studio chưa có cấu hình AI."));
        else
        {
            if (config.IsPrepaidTokenBudget)
                remaining = (await StudioResourceLedger.PoolOfWorkspaceAsync(db, workspaceId, ct))?.RemainingTokens;
            if (remaining <= 0 || remaining < reserved) errors.Add(new(ResultErrorCodes.AiTokensExhausted, "Studio không còn đủ token AI cho lượt vẽ này. Producer thêm token để dùng tiếp, hoặc bạn vẽ tay."));
        }
        // Nháp vá khung không tự kiểm (AiImageDraft.MarkReady)
        var selfCheck = kind == AiImageDraftKind.Page && model.IsSuccess
            ? await AiDraftVision.EstimateTokensAsync(db, workspaceId, promptContent.Sheets, ct) : 0L;
        return Result<PageEvaluation>.Success(new(target, tool, geometry.Value, prior, content, model.Value,
            new(estimated, reserved, remaining, tries, triesLimit, errors, selfCheck,
                selfCheck > 0 && settings.AutoFixImageDrafts && tries + 2 <= triesLimit),
            string.IsNullOrWhiteSpace(instruction) ? null : instruction.Trim(),
            promptContent, baseReferenceId, patchPanelId, changeRequest));
    }

    private static async Task CheckSheetsAsync(IPanelForgeDbContext db, IAssetStorage? storage, Guid seriesId,
        IReadOnlyList<PageSheet> sheets, int? limit, List<AiPageBlock> errors, CancellationToken ct)
    {
        static AiPageBlock Issue(PageSheet s, string code, string reason) =>
            new(code, $"{s.Name} ({s.Variant}): {reason}", s.PanelIds, s.Source.EntryId, s.Source.RevisionId, s.Name, s.Variant);
        foreach (var s in sheets.Where(s => !s.HasCanon))
            errors.Add(Issue(s, ResultErrorCodes.AiSheetMissing, "Biến thể chưa khoá Canon hoặc thiếu ảnh concept."));
        if (limit == null) return;
        if (storage != null && errors.Count == 0 && sheets.Count <= limit)
        {
            var result = await AiImageDraftRules.LoadSheetsAsync(db, storage, seriesId,
                sheets.Select(s => s.Source).ToList(), limit.Value, requireCanon: true, ct);
            foreach (var missing in result.Missing)
                errors.Add(Issue(sheets.First(s => s.Source.EntryId == missing.Source.EntryId && s.Source.RevisionId == missing.Source.RevisionId),
                    ResultErrorCodes.AiSheetMissing, missing.Reason));
        }
        foreach (var s in sheets.Skip(limit.Value))
            errors.Add(Issue(s, ResultErrorCodes.AiSheetLimit, "Không đủ chỗ tham chiếu. Hãy vẽ tay trang này."));
    }
}

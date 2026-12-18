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
    AiPageContent Content, AiImageModelChoice? Model, AiPageEstimateDto Estimate, string? Instruction);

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
        if (await auth.GetSeriesMemberRoleAsync(userId, chapter.SeriesId, ct) != WorkspaceRole.Artist) return forbidden;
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

    public static Task<int> CountTriesAsync(IPanelForgeDbContext db, Guid pageId, Guid stageId, CancellationToken ct) =>
        db.AiImageDrafts.CountAsync(d => d.PageId == pageId && d.PipelineStageId == stageId && d.CountsTowardTryLimit
            && (d.Kind == AiImageDraftKind.Page || d.Kind == AiImageDraftKind.Patch), ct);

    public static string[] BlockedTerms(IEnumerable<string> terms, params string?[] fields)
    {
        var inputs = fields.OfType<string>().Select(s => s.Normalize()).ToList();
        return terms.Where(t => inputs.Any(input => Regex.IsMatch(input,
            @"(?<!\w)" + Regex.Escape(t.Normalize()) + @"(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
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
        var (chapter, series, page, stage) = target;
        var workspaceId = series.WorkspaceId;
        var errors = new List<AiPageBlock>();
        if (parentId.HasValue)
        {
            var parent = await db.AiImageDrafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == parentId && d.Kind == AiImageDraftKind.Page
                && d.SeriesId == series.Id && d.ChapterId == chapterId && d.PageId == pageId && d.PipelineStageId == stageId, ct);
            if (parent == null) return Result<PageEvaluation>.Failure("Không tìm thấy nháp gốc.", ResultErrorCodes.NotFound);
            if (!parent.IsFinished) errors.Add(new(ResultErrorCodes.Conflict, "Nháp gốc còn đang chạy."));
            if (instruction is null) instruction = parent.Instruction;
        }
        var denied = await AssignmentAsync(db, auth, chapter, workspaceId, stageId, pageId, userId, CreateStates, ct);
        if (denied?.Code == ResultErrorCodes.Forbidden) return Result<PageEvaluation>.Failure(denied.Message, denied.Code);
        if (denied != null) errors.Insert(0, denied);
        var tool = AiImageStageRules.ToolForStage(stage.Slug);
        if (tool == AiImageTool.None || kind != AiImageDraftKind.Page)
            return Result<PageEvaluation>.Failure(kind != AiImageDraftKind.Page ? "Chưa hỗ trợ loại nháp này."
                : "Chỉ hỗ trợ Pencil, Ink và Color.", ResultErrorCodes.Validation);
        if (!chapter.IsContentEditable || chapter.Status == ChapterStatus.PreProduction)
            errors.Add(new(ResultErrorCodes.Conflict, "Chương chưa sản xuất hoặc đã khoá."));

        var model = await ChooseAsync(db, keys, series, ct);
        var caps = model.IsSuccess ? AiImageModels.Capabilities(model.Value!) : null;
        var panels = await db.Panels.AsNoTracking().Where(p => p.PageId == pageId).ToListAsync(ct);
        var geometry = PageGeometry.Read(page.WidthPx, page.HeightPx, panels, caps?.Canvases ?? []);
        if (!geometry.IsSuccess && (caps != null || geometry.ErrorCode != "PAGE_ASPECT_UNSUPPORTED"))
            errors.Add(new(geometry.ErrorCode!, geometry.ErrorMessage!, geometry.ErrorDetails as Guid[]));

        var tries = await CountTriesAsync(db, pageId, stageId, ct);
        if (tries >= series.AiTriesPerPageStage)
            errors.Add(new(ResultErrorCodes.AiTriesExhausted, "Đã hết lượt sinh nháp cho trang ở công đoạn này."));
        var pending = db.AiImageDrafts.AsNoTracking().Where(d => d.Status == AiImageDraftStatus.Queued || d.Status == AiImageDraftStatus.Running);
        if (await pending.AnyAsync(d => d.PageId == pageId && d.PipelineStageId == stageId && d.Kind == AiImageDraftKind.Page, ct))
            errors.Add(new(ResultErrorCodes.Conflict, "Trang đang có nháp chờ hoặc đang sinh ở công đoạn này."));

        ApprovedPriorPageInput? prior = null;
        if (tool is AiImageTool.LineArt or AiImageTool.FlatColor)
        {
            prior = await AiImageDraftRules.ResolveApprovedPriorPageInputAsync(db, chapterId, pageId, stageId, ct);
            if (prior.Reason != null) errors.Add(new(ResultErrorCodes.Conflict, prior.Reason));
        }
        var content = await AiPageContent.LoadAsync(db, series.Id, chapterId, panels, ct);
        await CheckSheetsAsync(db, storage, series.Id, content.Sheets, caps?.PageSheetLimit(tool), errors, ct);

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
        var terms = BlockedTerms(config?.ImageBlockedTerms ?? [], instruction);
        if (terms.Length > 0) errors.Add(new(ResultErrorCodes.AiBlockedTerms, "Lời dặn chứa từ bị cấm.", Terms: terms));
        var (estimated, reserved) = model.IsSuccess
            ? await AiImageModels.EstimateAsync(db, workspaceId, model.Value!, AiImageModels.Feature(AiPageContent.TemplateFor(tool)), ct)
            : (0L, 0L);
        var remaining = config?.RemainingTokens(DateTime.UtcNow);
        if (config == null) errors.Add(new(ResultErrorCodes.AiDisabled, "Studio chưa có cấu hình AI."));
        else
        {
            if (config.IsPrepaidTokenBudget)
                remaining = (await StudioResourceLedger.PoolOfWorkspaceAsync(db, workspaceId, ct))?.RemainingTokens;
            if (remaining <= 0 || remaining < reserved) errors.Add(new(ResultErrorCodes.AiQuotaExceeded, "Không đủ token để giữ chỗ."));
        }
        return Result<PageEvaluation>.Success(new(target, tool, geometry.Value, prior, content, model.Value,
            new(estimated, reserved, remaining, tries, series.AiTriesPerPageStage, errors),
            string.IsNullOrWhiteSpace(instruction) ? null : instruction.Trim()));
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

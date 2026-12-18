using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Queries.PageDrafts;

public sealed record GetAiImageEstimateQuery(Guid ChapterId, Guid PageId, Guid StageId, Guid UserId,
    AiImageDraftKind Kind = AiImageDraftKind.Page, Guid? PanelId = null, Guid? ChangeRequestId = null) : IRequest<Result<AiPageEstimateDto>>;

public sealed class GetAiImageEstimateQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth,
    IAiKeyProtector keys, AiAgentSettings settings) : IRequestHandler<GetAiImageEstimateQuery, Result<AiPageEstimateDto>>
{
    public async Task<Result<AiPageEstimateDto>> Handle(GetAiImageEstimateQuery q, CancellationToken ct)
    {
        if (q.Kind == AiImageDraftKind.Patch)
        {
            if (q.PanelId is not { } panelId || panelId == Guid.Empty
                || q.ChangeRequestId is not { } changeRequestId || changeRequestId == Guid.Empty)
                return Result<AiPageEstimateDto>.Failure("Ước tính vá khung cần đủ panelId và changeRequestId.", ResultErrorCodes.Validation);
            var patchResult = await AiPageDraftRules.EvaluatePatchAsync(db, auth, keys, settings, q.ChapterId, q.PageId,
                changeRequestId, panelId, q.UserId, q.StageId == Guid.Empty ? null : q.StageId, null, null, null, ct);
            return patchResult.IsSuccess ? Result<AiPageEstimateDto>.Success(patchResult.Value!.Estimate)
                : Result<AiPageEstimateDto>.Failure(patchResult.ErrorMessage!, patchResult.ErrorCode, patchResult.ErrorDetails);
        }

        var result = await AiPageDraftRules.EvaluateAsync(db, auth, keys, settings, q.ChapterId, q.PageId, q.StageId,
            q.UserId, q.Kind, null, null, null, ct);
        return result.IsSuccess ? Result<AiPageEstimateDto>.Success(result.Value!.Estimate)
            : Result<AiPageEstimateDto>.Failure(result.ErrorMessage!, result.ErrorCode, result.ErrorDetails);
    }
}

public sealed record ListPageAiImageDraftsQuery(Guid ChapterId, Guid PageId, Guid StageId, Guid UserId,
    bool IncludeDiscarded = false) : IRequest<Result<IReadOnlyList<AiImageDraftDto>>>;

public sealed class ListPageAiImageDraftsQueryHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth,
    IAiKeyProtector keys) : IRequestHandler<ListPageAiImageDraftsQuery, Result<IReadOnlyList<AiImageDraftDto>>>
{
    public async Task<Result<IReadOnlyList<AiImageDraftDto>>> Handle(ListPageAiImageDraftsQuery q, CancellationToken ct)
    {
        var target = await AiPageDraftRules.TargetAsync(db, q.ChapterId, q.PageId, q.StageId, ct);
        if (target == null) return Result<IReadOnlyList<AiImageDraftDto>>.Failure("Không tìm thấy trang hoặc công đoạn.", ResultErrorCodes.NotFound);
        var series = target.Series;
        if (await auth.GetSeriesMemberRoleAsync(q.UserId, series.Id, ct) == null)
            return Result<IReadOnlyList<AiImageDraftDto>>.Failure("Bạn không thuộc bộ truyện.", ResultErrorCodes.Forbidden);
        var tool = SeriesPipeline.Common.AiImageStageRules.ToolForStage(target.Stage.Slug);
        if (tool == AiImageTool.None)
            return Result<IReadOnlyList<AiImageDraftDto>>.Failure("Chỉ hỗ trợ Pencil, Ink và Color.", ResultErrorCodes.Validation);
        var drafts = await db.AiImageDrafts.AsNoTracking().Where(d => d.SeriesId == series.Id && d.ChapterId == q.ChapterId
            && d.PageId == q.PageId && d.PipelineStageId == q.StageId && (d.Kind == AiImageDraftKind.Page || d.Kind == AiImageDraftKind.Patch)
            && (q.IncludeDiscarded || d.Status != AiImageDraftStatus.Discarded)).OrderByDescending(d => d.CreatedAt).Take(100).ToListAsync(ct);
        var queued = await db.AiImageDrafts.AsNoTracking().Where(d => d.Status == AiImageDraftStatus.Queued)
            .Select(d => d.CreatedAt).ToListAsync(ct);
        var freshness = await AiImageDraftRules.FreshnessAsync(db, drafts, ct);
        var tries = await AiPageDraftRules.CountTriesAsync(db, q.PageId, q.StageId, ct);
        var reworkRound = await db.StageTasks.AsNoTracking()
            .Where(t => t.ChapterId == q.ChapterId && t.PageId == q.PageId && t.PipelineStageId == q.StageId
                        && t.Status != StageTaskStatus.Cancelled)
            .Select(t => (int?)t.ReworkRound)
            .FirstOrDefaultAsync(ct) ?? 0;
        var choice = await AiPageDraftRules.ChooseAsync(db, keys, series, ct);
        long? pageEstimate = choice.IsSuccess ? (await AiImageModels.EstimateAsync(db, series.WorkspaceId, choice.Value!,
            AiImageModels.Feature(AiPageContent.TemplateFor(tool)), ct)).EstimatedTokens : null;
        long? patchEstimate = choice.IsSuccess && drafts.Any(d => d.Kind == AiImageDraftKind.Patch)
            ? (await AiImageModels.EstimateAsync(db, series.WorkspaceId, choice.Value!,
                AiImageModels.Feature(AiPageContent.PatchTemplateFor(tool)), ct)).EstimatedTokens
            : null;
        return Result<IReadOnlyList<AiImageDraftDto>>.Success(drafts.Select(d => AiImageDraftDto.From(d,
            queued.Count(t => t <= d.CreatedAt), freshness.GetValueOrDefault(d.Id)) with
            {
                TriesUsed = tries,
                TriesLimit = AiPageDraftRules.TriesLimit(d.Kind, series.AiTriesPerPageStage, reworkRound),
                EstimatedTokens = d.Kind == AiImageDraftKind.Patch ? patchEstimate : pageEstimate
            }).ToList());
    }
}

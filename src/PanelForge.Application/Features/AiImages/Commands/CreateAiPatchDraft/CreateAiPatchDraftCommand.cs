using System.Text.Json;
using MediatR;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Domain.Entities.Ai;

namespace PanelForge.Application.Features.AiImages.Commands.CreateAiPatchDraft;

public sealed record CreateAiPatchDraftCommand(Guid ChapterId, Guid PageId, Guid ChangeRequestId, Guid PanelId,
    Guid UserId, string? Instruction = null, Guid? ParentDraftId = null)
    : IRequest<Result<AiImageDraftDto>>, ITransactionalCommand;

public sealed class CreateAiPatchDraftCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth,
    IAiKeyProtector keys, AiAgentSettings settings, IAssetStorage storage)
    : IRequestHandler<CreateAiPatchDraftCommand, Result<AiImageDraftDto>>
{
    public async Task<Result<AiImageDraftDto>> Handle(CreateAiPatchDraftCommand cmd, CancellationToken ct)
    {
        if (cmd.ChangeRequestId == Guid.Empty || cmd.PanelId == Guid.Empty)
            return Result<AiImageDraftDto>.Failure("Thiếu changeRequestId hoặc panelId.", ResultErrorCodes.Validation);

        await db.LockChapterAsync(cmd.ChapterId, ct);
        var result = await AiPageDraftRules.EvaluatePatchAsync(db, auth, keys, settings, cmd.ChapterId, cmd.PageId,
            cmd.ChangeRequestId, cmd.PanelId, cmd.UserId, expectedStageId: null, cmd.Instruction, cmd.ParentDraftId, storage, ct);
        if (!result.IsSuccess)
            return Result<AiImageDraftDto>.Failure(result.ErrorMessage!, result.ErrorCode, result.ErrorDetails);

        var evaluation = result.Value!;
        var estimate = evaluation.Estimate;
        if (estimate.Reasons.FirstOrDefault() is { } reason)
            return Result<AiImageDraftDto>.Failure(reason.Message, reason.Code, reason);

        var (_, series, _, stage) = evaluation.Target;
        var sheets = evaluation.PromptContent!.Sheets.Select(s => s.Source).ToArray();
        var snapshot = new PageDraftSnapshot(evaluation.Geometry!, sheets, cmd.ChangeRequestId);
        var model = evaluation.Model!;
        string prompt;
        try { prompt = evaluation.PromptContent.PatchPrompt(evaluation.Tool, evaluation.ChangeRequest!.Description, evaluation.Instruction); }
        catch (ArgumentException ex) { return Result<AiImageDraftDto>.Failure(ex.Message, ResultErrorCodes.Validation); }

        var draft = AiImageDraft.CreateForPatch(series.WorkspaceId, series.Id, cmd.ChapterId, cmd.PageId, stage.Id,
            evaluation.BaseReferenceId!.Value, cmd.PanelId, evaluation.Tool, cmd.UserId, evaluation.Instruction, prompt,
            AiPageContent.PatchTemplateFor(evaluation.Tool),
            JsonSerializer.Serialize(sheets.Select(s => s.RevisionId!.Value)),
            JsonSerializer.Serialize(sheets.Select(s => s.EntryId)),
            evaluation.Input?.ReferenceId, cmd.ParentDraftId, model.Provider, model.Model, snapshot.Write(),
            PageGeometry.Hash(snapshot.Geometry), evaluation.Input?.SourceReferenceIds,
            evaluation.Content.ContentFingerprint());
        draft.CreatedBy = cmd.UserId.ToString();
        db.AiImageDrafts.Add(draft);
        await db.SaveChangesAsync(ct);

        return Result<AiImageDraftDto>.Success(AiImageDraftDto.From(draft, await AiImageDraftRules.QueuePositionAsync(db, draft, ct))
            with { TriesUsed = estimate.TriesUsed + 1, TriesLimit = estimate.TriesLimit, EstimatedTokens = estimate.EstimatedTokens });
    }
}

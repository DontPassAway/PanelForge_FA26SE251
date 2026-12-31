using System.Text.Json;
using PanelForge.Domain.Entities.Ai;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.AiImages.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Commands.CreateAiPageDraft;

public sealed record CreateAiPageDraftCommand(Guid ChapterId, Guid PageId, Guid StageId, Guid UserId,
    string? Instruction = null, Guid? ParentDraftId = null, bool AutoFix = false) : IRequest<Result<AiImageDraftDto>>, ITransactionalCommand;

public sealed class CreateAiPageDraftCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth,
    IAiKeyProtector keys, AiAgentSettings settings, IAssetStorage storage)
    : IRequestHandler<CreateAiPageDraftCommand, Result<AiImageDraftDto>>
{
    public async Task<Result<AiImageDraftDto>> Handle(CreateAiPageDraftCommand cmd, CancellationToken ct)
    {
        await db.LockChapterAsync(cmd.ChapterId, ct);
        var result = await AiPageDraftRules.EvaluateAsync(db, auth, keys, settings, cmd.ChapterId, cmd.PageId, cmd.StageId,
            cmd.UserId, AiImageDraftKind.Page, cmd.Instruction, cmd.ParentDraftId, storage, ct);
        if (!result.IsSuccess) return Result<AiImageDraftDto>.Failure(result.ErrorMessage!, result.ErrorCode);
        var evaluation = result.Value!;
        var estimate = evaluation.Estimate;
        if (estimate.Reasons.FirstOrDefault() is { } reason)
            return Result<AiImageDraftDto>.Failure(reason.Message, reason.Code, reason);

        var series = evaluation.Target.Series;
        var sheets = evaluation.Content.Sheets.Select(s => s.Source).ToArray();
        var snapshot = new PageDraftSnapshot(evaluation.Geometry!, sheets);
        var model = evaluation.Model!;
        string prompt;
        try { prompt = evaluation.Content.Prompt(evaluation.Tool, evaluation.Instruction, evaluation.Geometry, series.ReadingDirection); }
        catch (ArgumentException ex) { return Result<AiImageDraftDto>.Failure(ex.Message, ResultErrorCodes.Validation); }
        var draft = AiImageDraft.CreateForPage(series.WorkspaceId, series.Id, cmd.ChapterId, cmd.PageId, cmd.StageId,
            evaluation.Tool, cmd.UserId, evaluation.Instruction, prompt, AiPageContent.TemplateFor(evaluation.Tool),
            JsonSerializer.Serialize(sheets.Select(s => s.RevisionId!.Value)), JsonSerializer.Serialize(sheets.Select(s => s.EntryId)),
            evaluation.Input?.ReferenceId, cmd.ParentDraftId, model.Provider, model.Model, snapshot.Write(),
            PageGeometry.Hash(snapshot.Geometry), evaluation.Input?.SourceReferenceIds, evaluation.Content.ContentFingerprint());
        draft.CreatedBy = cmd.UserId.ToString();
        if (cmd.AutoFix) draft.MarkAutoFix();
        db.AiImageDrafts.Add(draft);
        await db.SaveChangesAsync(ct);
        return Result<AiImageDraftDto>.Success(AiImageDraftDto.From(draft, await AiImageDraftRules.QueuePositionAsync(db, draft, ct))
            with { TriesUsed = estimate.TriesUsed + 1, TriesLimit = estimate.TriesLimit, EstimatedTokens = estimate.EstimatedTokens });
    }
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.SeriesMembers.Common;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

public sealed record SuggestTranslationCommand(Guid ChapterId, string Language, Guid PageId, Guid SourceElementId, Guid UserId)
    : IRequest<Result<TranslationSuggestionDto>>;

public sealed record TranslationSuggestionDto(string Text, string Provider, string SourceText);

public sealed class SuggestTranslationCommandHandler(
    IPanelForgeDbContext db, IPageRepository pages, IAiUsageService usage,
    IAiKeyProtector keyProtector, IAiClient ai, AiAgentSettings settings)
    : IRequestHandler<SuggestTranslationCommand, Result<TranslationSuggestionDto>>
{
    private const string TaskName = CopilotTasks.LettererTranslate;
    private const int MaxContextLength = 600;

    public async Task<Result<TranslationSuggestionDto>> Handle(SuggestTranslationCommand cmd, CancellationToken ct)
    {
        var loaded = await EditionWorkGuard.ForWriteAsync(db, cmd.ChapterId, cmd.Language, cmd.PageId, cmd.UserId, ct);
        if (!loaded.IsSuccess) return Fail(loaded.ErrorMessage!, loaded.ErrorCode!);
        var ctx = loaded.Value!;
        if (await SeriesRoles.RoleOfAsync(db, ctx.WorkspaceId, ctx.Chapter.SeriesId, cmd.UserId, ct) != WorkspaceRole.Letterer)
            return Fail("Chỉ Letterer được giao trang mới có thể yêu cầu gợi ý.", ResultErrorCodes.Forbidden);

        if (!await db.Pages.AnyAsync(p => p.Id == cmd.PageId && p.ChapterId == cmd.ChapterId, ct))
            return Fail("Trang không thuộc chương này.", ResultErrorCodes.NotFound);

        if (await db.PageTranslationReviews.AnyAsync(r => r.EditionId == ctx.Edition.Id
                && r.PageId == cmd.PageId && r.Status == PageTranslationStatus.Submitted, ct))
            return Fail("Hãy rút trang đã nộp trước khi yêu cầu gợi ý mới.", ResultErrorCodes.Conflict);

        var page = await pages.GetAsync(cmd.PageId, ct);
        if (page is null || !page.Elements.TryGetValue(cmd.SourceElementId, out var source)
            || source.IsRemoved || !Page.TextElementTypes.Contains(source.ElementType))
            return Fail("Không tìm thấy bóng thoại gốc trên trang.", ResultErrorCodes.NotFound);
        var sourceText = (source.RenderedText ?? source.Content)?.Trim();
        if (string.IsNullOrWhiteSpace(sourceText))
            return Fail("Bóng thoại gốc chưa có chữ.", ResultErrorCodes.Validation);

        var scriptLine = await db.ScriptLines.AsNoTracking()
            .FirstOrDefaultAsync(l => l.Id == source.ScriptLineId && l.Scene.ChapterId == cmd.ChapterId, ct);
        var scene = scriptLine is null ? null : await db.Scenes.AsNoTracking()
            .FirstOrDefaultAsync(s => s.ChapterId == cmd.ChapterId && s.Id == scriptLine.SceneId, ct);
        var neighbors = page.Elements.Values
            .Where(e => e.ElementId != source.ElementId && !e.IsRemoved && Page.TextElementTypes.Contains(e.ElementType))
            .OrderBy(e => Math.Abs((long)e.ZIndex - source.ZIndex)).Take(8)
            .OrderBy(e => e.ZIndex).Select(e => Clip(e.RenderedText ?? e.Content) ?? "").ToList();
        if (scriptLine is not null)
        {
            var lines = db.ScriptLines.AsNoTracking().Where(l => l.SceneId == scriptLine.SceneId);
            var before = await lines.Where(l => l.LineOrder < scriptLine.LineOrder)
                .OrderByDescending(l => l.LineOrder).Take(4).ToListAsync(ct);
            var after = await lines.Where(l => l.LineOrder > scriptLine.LineOrder)
                .OrderBy(l => l.LineOrder).Take(4).ToListAsync(ct);
            neighbors = before.AsEnumerable().Reverse().Concat(after)
                .Select(l => $"{l.Kind} {l.SpeakerLabel}: {Clip(l.Text ?? l.DialogueText ?? l.StageDirection)}").ToList();
        }
        var bible = (await AiSnapshotBuilder.BuildBibleAsync(db, ctx.Chapter, ct) ?? [])
            .Where(b => b.EntryId == source.SpeakerId || b.Category == nameof(BibleEntryCategory.Terminology)
                || (!string.IsNullOrWhiteSpace(b.Name) && (sourceText.Contains(b.Name, StringComparison.OrdinalIgnoreCase)
                    || neighbors.Any(n => n.Contains(b.Name, StringComparison.OrdinalIgnoreCase)))))
            .OrderByDescending(b => b.EntryId == source.SpeakerId).Take(10).ToList();
        var input = new CopilotLine(source.ScriptLineId ?? source.ElementId, source.SpeakerId, sourceText,
            Clip(scriptLine?.StageDirection), neighbors, scriptLine?.SpeakerLabel);
        var translation = new TranslationContext(ctx.Chapter.Series.OriginalLanguage, ctx.Language,
            Clip(scene?.Heading), Clip(scene?.Summary));

        var gate = await CopilotGate.ResolveAsync(db, usage, settings, keyProtector,
            ctx.WorkspaceId, ctx.Chapter.SeriesId, cmd.UserId, $"AiAgents.Copilot.{TaskName}", ct);
        if (!gate.IsSuccess) return Fail(gate.ErrorMessage!, gate.ErrorCode!);
        var provider = gate.Value!;
        var apiKey = CopilotGate.ApiKey(keyProtector, provider);
        var run = AiWorkflowRun.Create(ctx.WorkspaceId, ctx.Chapter.SeriesId, cmd.ChapterId, scene?.Id,
            cmd.UserId, provider.Provider, provider.Model, TaskName, ctx.Chapter.Series.ReadingDirection,
            0, ctx.Chapter.VersionVector, null,
            AiJson.Serialize(new { cmd.PageId, cmd.SourceElementId, translation }), AiJson.Serialize(bible.Select(b => b.RevisionId)),
            AiWorkflowType.Copilot);
        db.AiWorkflowRuns.Add(run);
        await db.SaveChangesAsync(ct);

        var now = DateTime.UtcNow;
        var response = apiKey.Length == 0
            ? new CopilotResponse(false, null, null, "", "", null, null, 0, now, now,
                ResultErrorCodes.AiUnavailable, "Studio chưa có API key dùng được. Admin hãy chọn API chữ trong Cấu hình AI.")
            : await ai.RunCopilotAsync(new CopilotRequest(TaskName, provider.Provider, provider.Model, apiKey,
                input, bible, null, null, AccountId: provider.AccountId, Translation: translation), ct);
        if (response.Succeeded && CopilotRules.Validate(TaskName, sourceText, response.Text, null).Count > 0)
            response = response with { Succeeded = false, ErrorCode = "INVALID_OUTPUT", ErrorMessage = "AI chưa trả về câu dịch hợp lệ." };

        await CopilotGate.RecordStepAsync(db, usage, settings, run, AiAgentType.Letterer, provider, TaskName,
            response, translation, new { cmd.PageId, cmd.SourceElementId },
            response.Succeeded ? AiJson.Serialize(new { response.Text }) : null, cmd.UserId, ct);
        if (response.Succeeded)
            run.MarkCompleted();
        else
            run.MarkFailed(response.ErrorCode ?? ResultErrorCodes.AiUnavailable, response.ErrorMessage);
        await db.SaveChangesAsync(ct);

        return response.Succeeded
            ? Result<TranslationSuggestionDto>.Success(new(response.Text!.Trim(), provider.Provider, sourceText))
            : Fail(response.ErrorMessage ?? "AI chưa trả được gợi ý dịch.", CopilotGate.FailureCode(response));
    }

    private static string? Clip(string? text) => text is { Length: > MaxContextLength } ? text[..MaxContextLength] : text;
    private static Result<TranslationSuggestionDto> Fail(string error, string code)
        => Result<TranslationSuggestionDto>.Failure(error, code);
}

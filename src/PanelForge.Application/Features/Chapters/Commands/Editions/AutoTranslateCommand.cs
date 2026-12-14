using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.SeriesMembers.Common;
using PanelForge.Application.Features.Translation;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

public sealed record AutoTranslateCommand(
    Guid ChapterId, string Language, Guid PageId, Guid RequestId, IReadOnlyList<Guid>? ElementIds, Guid UserId)
    : IRequest<Result<TranslationSuggestionBatch>>;

public sealed record TranslationSuggestion(
    Guid ElementId, string Text, string SourceText, string AcceptanceToken);

public sealed record TranslationSuggestionBatch(
    TranslationProvider Provider, bool IsFallbackUsed, IReadOnlyList<TranslationSuggestion> Elements);

public sealed record TranslationSuggestionTicket(
    Guid UserId, Guid EditionId, Guid PageId, Guid SourceId, int SourceVersion,
    Guid? TargetId, int? TargetVersion, string Text, TranslationProvider Provider, bool IsFallbackUsed);

public interface ITranslationSuggestionTokens
{
    string Protect(TranslationSuggestionTicket ticket);
    TranslationSuggestionTicket? Read(string token);
}

public sealed class AutoTranslateCommandHandler(
    IPanelForgeDbContext db, IPageRepository pages, ITranslationSuggestionTokens tokens, IAiUsageService usage,
    AiAgentSettings settings, IAiKeyProtector protector, IAiClient aiClient)
    : IRequestHandler<AutoTranslateCommand, Result<TranslationSuggestionBatch>>
{
    public async Task<Result<TranslationSuggestionBatch>> Handle(AutoTranslateCommand cmd, CancellationToken ct)
    {
        if (cmd.RequestId == Guid.Empty || cmd.ElementIds is { Count: < 1 or > 25 }
            || cmd.ElementIds is { } ids && (ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Count))
            return Fail(ResultErrorCodes.Validation, "Cần requestId và tối đa 25 ID bóng gốc khác nhau.");

        var guard = await EditionWorkGuard.ForWriteAsync(db, cmd.ChapterId, cmd.Language, cmd.PageId, cmd.UserId, ct);
        if (!guard.IsSuccess) return Fail(guard.ErrorCode!, guard.ErrorMessage!);
        var ctx = guard.Value!;
        if (!EditionWorkGuard.IsTranslatorRole(
                await SeriesRoles.RoleOfAsync(db, ctx.WorkspaceId, ctx.Chapter.SeriesId, cmd.UserId, ct), ctx.Chapter.Series))
            return Fail(ResultErrorCodes.Forbidden, "Chỉ người được giao dịch trang mới có thể gọi dịch.");
        if (!await db.Pages.AnyAsync(p => p.Id == cmd.PageId && p.ChapterId == cmd.ChapterId, ct))
            return Fail(ResultErrorCodes.NotFound, "Trang không thuộc chương này.");
        if (await db.PageTranslationReviews.AsNoTracking().AnyAsync(r => r.EditionId == ctx.Edition.Id
            && r.PageId == cmd.PageId && r.Status == PageTranslationStatus.Submitted, ct))
            return Fail(ResultErrorCodes.Conflict, "Hãy rút trang đã nộp trước khi yêu cầu gợi ý mới.");

        var page = await pages.GetAsync(cmd.PageId, ct);
        if (page is null || page.IsDeleted || page.ChapterId != cmd.ChapterId)
            return Fail(ResultErrorCodes.NotFound, "Không tìm thấy trang.");

        var sources = page.Elements.Values.Where(e => !e.IsRemoved && Page.TextElementTypes.Contains(e.ElementType)
            && !string.IsNullOrWhiteSpace(e.RenderedText ?? e.Content)).ToDictionary(e => e.ElementId);
        var selected = cmd.ElementIds ?? sources.Values.OrderBy(e => e.ZIndex).ThenBy(e => e.ElementId)
            .Select(e => e.ElementId).ToArray();
        if (selected.Count == 0 || selected.Any(id => !sources.ContainsKey(id)))
            return Fail(TranslationErrors.SourceUnavailable, "Lô dịch có bóng gốc không còn chữ hoặc không thuộc trang.");
        var elements = selected.Select(id => new TranslationText(id, (sources[id].RenderedText ?? sources[id].Content)!.Trim())).ToArray();
        // Plan 16 LTD-21: dịch lẻ một bóng vẫn thấy các câu khác của trang để hiểu nghĩa
        var chosen = selected.ToHashSet();
        var pageContext = sources.Values.Where(e => !chosen.Contains(e.ElementId))
            .OrderBy(e => e.ZIndex).ThenBy(e => e.ElementId)
            .Select(e => (e.RenderedText ?? e.Content)!.Trim())
            .ToArray();

        var result = await TranslationCopilot.TranslateAsync(db, usage, settings, protector, aiClient, ctx.WorkspaceId,
            ctx.Chapter, cmd.UserId,
            new(ctx.Chapter.Series.OriginalLanguage, ctx.Language, elements, PageContext: pageContext), ct);
        if (!result.IsSuccess) return Fail(result.ErrorCode!, result.ErrorMessage!);
        var translated = result.Value!;
        var targets = page.ActiveTranslationLayer(ctx.Language).ToLookup(e => e.SourceElementId);
        var suggestions = translated.Value.Select((element, index) =>
        {
            var target = targets[element.ElementId].FirstOrDefault();
            var ticket = new TranslationSuggestionTicket(cmd.UserId, ctx.Edition.Id, page.Id,
                element.ElementId, sources[element.ElementId].Version, target?.ElementId, target?.Version,
                element.Text.Trim(), translated.Provider, translated.IsFallbackUsed);
            return new TranslationSuggestion(element.ElementId, ticket.Text, elements[index].Text, tokens.Protect(ticket));
        }).ToArray();
        return Result<TranslationSuggestionBatch>.Success(new(translated.Provider, translated.IsFallbackUsed, suggestions));
    }

    private static Result<TranslationSuggestionBatch> Fail(string code, string message) =>
        Result<TranslationSuggestionBatch>.Failure(message, code);
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.SeriesMembers.Common;
using PanelForge.Application.Features.Translation;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>
/// Plan 14 §3.5 (TASK-14.9): gợi ý AI cho một SFX gốc khi dịch. Không ghi gì vào bóng dịch:
/// mỗi chữ tương đương kèm một vé chấp nhận như gợi ý dịch thường, chỉ ghi khi Letterer bấm Dùng.
/// </summary>
public sealed record SuggestSfxCommand(
    Guid ChapterId, string Language, Guid PageId, Guid SourceElementId, Guid RequestId, Guid UserId)
    : IRequest<Result<SfxSuggestionDto>>;

public sealed record SfxSuggestionOptionDto(string Text, string AcceptanceToken);

public sealed record SfxSuggestionDto(
    TranslationProvider Provider, bool IsFallbackUsed, string SourceText, string? Reading, string? Meaning,
    IReadOnlyList<SfxSuggestionOptionDto> Options, string? Gloss, IReadOnlyList<SfxHintLibraryMatch> Library);

public sealed class SuggestSfxCommandHandler(
    IPanelForgeDbContext db, IPageRepository pages, TranslationOrchestrator translator, ITranslationSuggestionTokens tokens)
    : IRequestHandler<SuggestSfxCommand, Result<SfxSuggestionDto>>
{
    public const int MaxLibraryMatches = 5;
    public const int MaxActionContextLength = 500;

    public async Task<Result<SfxSuggestionDto>> Handle(SuggestSfxCommand cmd, CancellationToken ct)
    {
        if (cmd.RequestId == Guid.Empty || cmd.SourceElementId == Guid.Empty)
            return Fail(ResultErrorCodes.Validation, "Cần requestId và ID SFX gốc.");

        var guard = await EditionWorkGuard.ForWriteAsync(db, cmd.ChapterId, cmd.Language, cmd.PageId, cmd.UserId, ct);
        if (!guard.IsSuccess) return Fail(guard.ErrorCode!, guard.ErrorMessage!);
        var ctx = guard.Value!;
        if (await SeriesRoles.RoleOfAsync(db, ctx.WorkspaceId, ctx.Chapter.SeriesId, cmd.UserId, ct) != WorkspaceRole.Letterer)
            return Fail(ResultErrorCodes.Forbidden, "Chỉ Letterer được giao trang mới có thể gọi gợi ý SFX.");
        if (await db.PageTranslationReviews.AsNoTracking().AnyAsync(r => r.EditionId == ctx.Edition.Id
            && r.PageId == cmd.PageId && r.Status == PageTranslationStatus.Submitted, ct))
            return Fail(ResultErrorCodes.Conflict, "Hãy rút trang đã nộp trước khi yêu cầu gợi ý mới.");

        var page = await pages.GetAsync(cmd.PageId, ct);
        if (page is null || page.IsDeleted || page.ChapterId != cmd.ChapterId)
            return Fail(ResultErrorCodes.NotFound, "Không tìm thấy trang.");
        if (!page.Elements.TryGetValue(cmd.SourceElementId, out var source) || source.IsRemoved
            || source.ElementType != "SOUND_EFFECT" || string.IsNullOrWhiteSpace(source.RenderedText ?? source.Content))
            return Fail(TranslationErrors.SourceUnavailable, "Bóng gốc không phải SFX còn chữ trên trang này.");
        var sourceText = (source.RenderedText ?? source.Content)!.Trim();

        var originalLanguage = ctx.Chapter.Series.OriginalLanguage;
        var library = await LibraryMatchesAsync(source, sourceText, originalLanguage, ctx.Language, ct);
        var action = await ActionContextAsync(source, ct);

        var result = await translator.SuggestSfxAsync(ctx.WorkspaceId, ctx.Chapter.SeriesId, ctx.Chapter.Id, cmd.RequestId,
            new SfxHintRequest(originalLanguage, ctx.Language, sourceText, action, library), ct);
        if (!result.IsSuccess) return Fail(result.ErrorCode!, result.ErrorMessage!);

        var hint = result.Value!.Hint;
        var target = page.ActiveTranslationLayer(ctx.Language).FirstOrDefault(e => e.SourceElementId == source.ElementId);
        var options = hint.Options.Select(text => new SfxSuggestionOptionDto(text, tokens.Protect(
            new TranslationSuggestionTicket(cmd.UserId, ctx.Edition.Id, page.Id, source.ElementId, source.Version,
                target?.ElementId, target?.Version, text, result.Value.Provider, result.Value.IsFallbackUsed)))).ToArray();
        return Result<SfxSuggestionDto>.Success(new(result.Value.Provider, result.Value.IsFallbackUsed, sourceText,
            hint.Reading, hint.Meaning, options, hint.Gloss, library));
    }

    /// <summary>Mục kho khớp chữ gốc (liên kết từ dòng kịch bản trước, rồi theo chữ), viết ở ngôn ngữ đích.</summary>
    private async Task<List<SfxHintLibraryMatch>> LibraryMatchesAsync(
        ElementState source, string sourceText, string originalLanguage, string targetLanguage, CancellationToken ct)
    {
        Guid? linked = source.ScriptLineId is { } lineId
            ? await db.ScriptLines.AsNoTracking().Where(l => l.Id == lineId).Select(l => l.SfxEntryId).FirstOrDefaultAsync(ct)
            : null;
        var text = sourceText.ToLower();
        var entries = await db.SfxEntries.AsNoTracking().Include(e => e.Variants)
            .Where(e => !e.IsArchived && e.Variants.Any(v => v.Language == targetLanguage)
                && (e.Id == linked || e.Variants.Any(v => v.Language == originalLanguage
                    && (v.Text.ToLower() == text || (v.Reading != null && v.Reading.ToLower() == text)))))
            .ToListAsync(ct);
        return entries
            .OrderByDescending(e => e.Id == linked)
            .Take(MaxLibraryMatches)
            .Select(e => e.Variants.Where(v => v.Language == targetLanguage).OrderByDescending(v => v.IsPrimary).First())
            .Select(v => new SfxHintLibraryMatch(v.Text, v.Reading, v.Meaning))
            .ToList();
    }

    /// <summary>Dòng mô tả hành động của khung chứa SFX, theo thứ tự kịch bản.</summary>
    private async Task<string?> ActionContextAsync(ElementState source, CancellationToken ct)
    {
        if (source.PanelId is not { } panelId) return null;
        var lines = await db.ScriptLines.AsNoTracking()
            .Where(l => l.PanelId == panelId && l.Kind == ScriptLineKind.Action && l.Text != null)
            .OrderBy(l => l.LineOrder).Select(l => l.Text!).ToListAsync(ct);
        var action = string.Join(" ", lines.Select(l => l.Trim())).Trim();
        return action.Length == 0 ? null : action.Length > MaxActionContextLength ? action[..MaxActionContextLength] : action;
    }

    private static Result<SfxSuggestionDto> Fail(string code, string message) =>
        Result<SfxSuggestionDto>.Failure(message, code);
}

using MediatR;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Entities.Content;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>
/// BR-34: người được giao (hoặc Producer) thêm (<see cref="ElementId"/> null) hoặc sửa một bóng trên lớp bản dịch của trang.
/// Tranh và bóng gốc không đổi. BR-11: <see cref="ExpectedVersion"/> chặn ghi đè bóng người khác vừa sửa.
/// </summary>
public sealed record UpsertTranslationElementCommand(
    Guid PageId, string LanguageCode, Guid? ElementId, string ElementType,
    double X, double Y, double Width, double Height, double Rotation, int ZIndex,
    string? Text, TextStyle? Style, string? OverflowAckReason, int? ExpectedVersion, Guid UserId)
    : IRequest<Result<TranslationElementDto>>;

public sealed class UpsertTranslationElementCommandHandler
    : IRequestHandler<UpsertTranslationElementCommand, Result<TranslationElementDto>>
{
    private const int MaxTextLength = 2000;

    private readonly IPanelForgeDbContext _db;
    private readonly IPageRepository _pages;

    public UpsertTranslationElementCommandHandler(IPanelForgeDbContext db, IPageRepository pages)
    {
        _db = db;
        _pages = pages;
    }

    public async Task<Result<TranslationElementDto>> Handle(UpsertTranslationElementCommand cmd, CancellationToken ct)
    {
        static Result<TranslationElementDto> Fail(string msg, string? code) => Result<TranslationElementDto>.Failure(msg, code);

        if (cmd.Text is { Length: > MaxTextLength })
            return Fail($"Chữ dịch vượt quá {MaxTextLength} ký tự.", ResultErrorCodes.Validation);

        var page = await _pages.GetAsync(cmd.PageId, ct);
        if (page is null || page.IsDeleted)
            return Fail($"Page {cmd.PageId} không tồn tại.", ResultErrorCodes.NotFound);

        var guard = await EditionWorkGuard.ForWriteAsync(_db, page.ChapterId, cmd.LanguageCode, cmd.UserId, ct);
        if (!guard.IsSuccess) return Fail(guard.ErrorMessage!, guard.ErrorCode);
        var lang = guard.Value!.Language;

        try
        {
            if (cmd.ElementId is { } id) page.EnsureTranslationElementVersion(lang, id, cmd.ExpectedVersion);
            var elementId = page.UpsertTranslationElement(lang, cmd.ElementId, cmd.ElementType,
                cmd.X, cmd.Y, cmd.Width, cmd.Height, cmd.Rotation, cmd.ZIndex, cmd.Text, cmd.Style, cmd.OverflowAckReason, cmd.UserId);
            if (page.UncommittedEvents.Count > 0) await _pages.SaveAsync(page, ct);
            return Result<TranslationElementDto>.Success(EditionWorkGuard.ToDto(page, page.TranslationLayers[lang][elementId]));
        }
        catch (ArgumentException ex)
        {
            return Fail(ex.Message, ResultErrorCodes.Validation);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ConcurrentPageUpdateException)
        {
            return Fail(ex.Message, ResultErrorCodes.Conflict);
        }
    }
}

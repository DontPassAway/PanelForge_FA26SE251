using MediatR;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>BR-34: người được giao (hoặc Producer) xóa mềm một bóng khỏi lớp bản dịch của trang.</summary>
public sealed record RemoveTranslationElementCommand(
    Guid PageId, string LanguageCode, Guid ElementId, int? ExpectedVersion, Guid UserId) : IRequest<Result<bool>>;

public sealed class RemoveTranslationElementCommandHandler : IRequestHandler<RemoveTranslationElementCommand, Result<bool>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IPageRepository _pages;

    public RemoveTranslationElementCommandHandler(IPanelForgeDbContext db, IPageRepository pages)
    {
        _db = db;
        _pages = pages;
    }

    public async Task<Result<bool>> Handle(RemoveTranslationElementCommand cmd, CancellationToken ct)
    {
        var page = await _pages.GetAsync(cmd.PageId, ct);
        if (page is null || page.IsDeleted)
            return Result<bool>.Failure($"Page {cmd.PageId} không tồn tại.", ResultErrorCodes.NotFound);

        var guard = await EditionWorkGuard.ForWriteAsync(_db, page.ChapterId, cmd.LanguageCode, cmd.UserId, ct);
        if (!guard.IsSuccess) return Result<bool>.Failure(guard.ErrorMessage!, guard.ErrorCode);
        var lang = guard.Value!.Language;

        try
        {
            page.EnsureTranslationElementVersion(lang, cmd.ElementId, cmd.ExpectedVersion);
            page.RemoveTranslationElement(lang, cmd.ElementId, cmd.UserId);
            await _pages.SaveAsync(page, ct);
            return Result<bool>.Success(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ConcurrentPageUpdateException)
        {
            return Result<bool>.Failure(ex.Message, ResultErrorCodes.Conflict);
        }
    }
}

using PanelForge.Application.Features.Assignments.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>BR-34: người được giao (hoặc Producer) xóa mềm một bóng khỏi lớp bản dịch của trang.</summary>
public sealed record RemoveTranslationElementCommand(
    Guid PageId, string LanguageCode, Guid ElementId, int? ExpectedVersion, Guid UserId) : IRequest<Result<bool>>, ITransactionalCommand;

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

        if (await WorkScopeGuard.AwaitingReviewAsync(_db, page.ChapterId, page.Id, ct) is { } pending)
            return Result<bool>.Failure(pending.Message, pending.Code);

        var guard = await EditionWorkGuard.ForWriteAsync(_db, page.ChapterId, cmd.LanguageCode, page.Id, cmd.UserId, ct);
        if (!guard.IsSuccess) return Result<bool>.Failure(guard.ErrorMessage!, guard.ErrorCode);
        var (chapter, _, lang, edition) = guard.Value!;

        var review = await _db.PageTranslationReviews
            .FirstOrDefaultAsync(r => r.EditionId == edition.Id && r.PageId == page.Id, ct);
        if (review?.Status == Domain.Enums.PageTranslationStatus.Submitted)
            return Result<bool>.Failure("Trang đã nộp và đang chờ thẩm định. Phải rút lại (Recall) trước khi chỉnh sửa.", ResultErrorCodes.Conflict);

        // Tạo lớp dịch lười nếu chưa có
        page = await EditionWorkGuard.EnsurePageTranslationLayerAsync(_pages, page, lang, cmd.UserId, ct);

        try
        {
            page.EnsureTranslationElementVersion(lang, cmd.ElementId, cmd.ExpectedVersion);
            page.RemoveTranslationElement(lang, cmd.ElementId, cmd.UserId);
            await _pages.SaveAsync(page, ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ConcurrentPageUpdateException)
        {
            return Result<bool>.Failure(ex.Message, ResultErrorCodes.Conflict);
        }

        // Sau khi kiểm version và ghi Marten thành công: nếu trang đã duyệt thì mới hạ Approved và lưu EF
        if (review?.Status == Domain.Enums.PageTranslationStatus.Approved)
        {
            review.DemoteToInProgress("Người dịch chỉnh sửa lại bản dịch trên trang đã duyệt.");
            if (edition.Status == Domain.Enums.EditionStatus.EditorApproved)
            {
                edition.InvalidateEditorApproval();
            }
            await EditionWorkGuard.NotifyPageDemotedAsync(_db, chapter, chapter.Series.WorkspaceId, page.PageNumber, lang, cmd.UserId, ct);
            await _db.SaveChangesAsync(ct);
        }

        return Result<bool>.Success(true);
    }
}

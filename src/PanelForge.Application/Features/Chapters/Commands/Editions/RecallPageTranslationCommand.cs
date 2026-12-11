using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>
/// TASK-10.6: Letterer rút lại trang đã nộp để chỉnh sửa khi đang ở trạng thái Submitted (chưa được Editor duyệt).
/// </summary>
public sealed record RecallPageTranslationCommand(
    Guid ChapterId,
    string LanguageCode,
    Guid PageId,
    Guid UserId
) : IRequest<Result<PageTranslationReviewDto>>;

public sealed class RecallPageTranslationCommandHandler
    : IRequestHandler<RecallPageTranslationCommand, Result<PageTranslationReviewDto>>
{
    private readonly IPanelForgeDbContext _db;

    public RecallPageTranslationCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<PageTranslationReviewDto>> Handle(
        RecallPageTranslationCommand cmd, CancellationToken ct)
    {
        var loaded = await EditionWorkGuard.LoadAsync(_db, cmd.ChapterId, cmd.LanguageCode, ct);
        if (!loaded.IsSuccess)
            return Result<PageTranslationReviewDto>.Failure(loaded.ErrorMessage!, loaded.ErrorCode);

        var (_, _, _, edition) = loaded.Value!;

        var review = await _db.PageTranslationReviews
            .Include(r => r.SubmittedByUser)
            .Include(r => r.ReviewedByUser)
            .FirstOrDefaultAsync(r => r.EditionId == edition.Id && r.PageId == cmd.PageId, ct);

        if (review is null)
            return Result<PageTranslationReviewDto>.Failure("Trang này chưa từng được nộp bản dịch.", ResultErrorCodes.NotFound);

        // Quyết định 15: Chỉ người đang được giao dịch trang mới có quyền rút lại trang
        if ((review.AssigneeUserId ?? edition.AssigneeUserId) != cmd.UserId)
            return Result<PageTranslationReviewDto>.Failure("Chỉ người được giao dịch trang này mới có quyền rút lại trang.", ResultErrorCodes.Forbidden);

        try
        {
            review.Recall(cmd.UserId);
        }
        catch (InvalidOperationException ex)
        {
            return Result<PageTranslationReviewDto>.Failure(ex.Message, ResultErrorCodes.Conflict);
        }

        // TASK-10.6: Nếu không còn trang nào ở trạng thái Submitted thì ấn bản InReview -> Draft
        if (edition.Status == EditionStatus.InReview)
        {
            var hasOtherSubmitted = await _db.PageTranslationReviews
                .AnyAsync(r => r.EditionId == edition.Id && r.Id != review.Id && r.Status == PageTranslationStatus.Submitted, ct);
            if (!hasOtherSubmitted)
            {
                edition.RecallToDraft();
            }
        }

        await _db.SaveChangesAsync(ct);
        return Result<PageTranslationReviewDto>.Success(PageTranslationReviewMapping.ToDto(review));
    }
}

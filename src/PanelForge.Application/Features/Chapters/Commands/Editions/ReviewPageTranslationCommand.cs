using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>
/// TASK-10.6: Editor thẩm định bản dịch của một trang (Approved hoặc ReworkRequired).
/// Quy tắc 4 mắt (BR-06): Editor thẩm định không được là người nộp trang hoặc người được giao ấn bản.
/// </summary>
public sealed record ReviewPageTranslationCommand(
    Guid ChapterId,
    string LanguageCode,
    Guid PageId,
    Guid UserId,
    PageTranslationReviewAction Action,
    string? Note = null,
    IReadOnlyList<EditionBalloonRequestItem>? Balloons = null
) : IRequest<Result<PageTranslationReviewDto>>;

public sealed class ReviewPageTranslationCommandHandler
    : IRequestHandler<ReviewPageTranslationCommand, Result<PageTranslationReviewDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IPageRepository _pages;

    public ReviewPageTranslationCommandHandler(IPanelForgeDbContext db, IPageRepository pages)
    {
        _db = db;
        _pages = pages;
    }

    public async Task<Result<PageTranslationReviewDto>> Handle(
        ReviewPageTranslationCommand cmd, CancellationToken ct)
    {
        var loaded = await EditionWorkGuard.LoadAsync(_db, cmd.ChapterId, cmd.LanguageCode, ct);
        if (!loaded.IsSuccess)
            return Result<PageTranslationReviewDto>.Failure(loaded.ErrorMessage!, loaded.ErrorCode);

        var (chapter, _, normLang, edition) = loaded.Value!;

        var review = await _db.PageTranslationReviews
            .Include(r => r.SubmittedByUser)
            .Include(r => r.ReviewedByUser)
            .FirstOrDefaultAsync(r => r.EditionId == edition.Id && r.PageId == cmd.PageId, ct);

        if (review is null || review.Status != PageTranslationStatus.Submitted)
            return Result<PageTranslationReviewDto>.Failure(
                $"Trang này đang ở trạng thái {review?.Status.ToString() ?? "NotStarted"}, chỉ có thể thẩm định khi ở trạng thái Submitted.",
                ResultErrorCodes.Conflict);

        // AC #3: Editor không tự duyệt trang mình nộp (403)
        if (review.SubmittedByUserId == cmd.UserId || (review.AssigneeUserId ?? edition.AssigneeUserId) == cmd.UserId)
            return Result<PageTranslationReviewDto>.Failure(
                "Quy tắc 4 mắt (BR-06): Editor thẩm định bản dịch phải khác với người dịch/nộp.",
                ResultErrorCodes.Forbidden);

        if (cmd.Action == PageTranslationReviewAction.Approve)
        {
            var page = await _db.Pages.FirstOrDefaultAsync(p => p.Id == cmd.PageId && p.ChapterId == cmd.ChapterId, ct);
            if (page is null)
                return Result<PageTranslationReviewDto>.Failure($"Trang {cmd.PageId} không tồn tại trong chương này.", ResultErrorCodes.NotFound);

            var pageAgg = await _pages.GetAsync(cmd.PageId, ct);
            if (pageAgg is null)
                return Result<PageTranslationReviewDto>.Failure($"Không tìm thấy dữ liệu trang {cmd.PageId}.", ResultErrorCodes.NotFound);

            var fingerprint = EditionWorkGuard.TranslationLayerFingerprint(pageAgg, normLang);
            if (review.SubmittedLayerFingerprint is { } submitted && submitted != fingerprint)
                return Result<PageTranslationReviewDto>.Failure(
                    "Lớp dịch đã thay đổi sau lần nộp. Cần rút và nộp lại trang trước khi duyệt.", ResultErrorCodes.Conflict);

            var dialoguePages = await EditionWorkGuard.PagesWithScriptDialogueAsync(_db, cmd.ChapterId, ct);
            var validation = EditionWorkGuard.ValidatePageSubmission(pageAgg, normLang, chapter.Series.ReadingDirection,
                page.PageNumber, dialoguePages.Contains(page.Id), await SfxGloss.ZonesAsync(_db, page.Id, ct));
            if (!validation.IsSuccess)
                return Result<PageTranslationReviewDto>.Failure(
                    $"Không thể duyệt trang khi còn lỗi: {validation.ErrorMessage}",
                    ResultErrorCodes.Conflict);

            try
            {
                review.Review(PageTranslationStatus.Approved, cmd.UserId, cmd.Note, fingerprint);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                return Result<PageTranslationReviewDto>.Failure(ex.Message, ResultErrorCodes.Conflict);
            }

            // Kiểm tra nếu 100% trang của chương đều đã Approved -> Edition chuyển sang EditorApproved
            var pageIds = await _db.Pages.AsNoTracking().Where(p => p.ChapterId == cmd.ChapterId).Select(p => p.Id).ToListAsync(ct);
            var approvedCount = await _db.PageTranslationReviews.CountAsync(r =>
                r.EditionId == edition.Id && pageIds.Contains(r.PageId) && r.Status == PageTranslationStatus.Approved && r.Id != review.Id, ct);

            if (approvedCount + 1 >= pageIds.Count)
            {
                edition.ReviewApprove();
            }
        }
        else if (cmd.Action == PageTranslationReviewAction.ReworkRequired)
        {
            // IMP-8.5: trả sửa phải chỉ ra từng bóng của trang này, mỗi bóng một nhận xét; Note là nhận xét chung tuỳ chọn.
            var requests = await EditionBalloonRequests.BuildAsync(
                _pages, cmd.Balloons, [cmd.PageId], edition.Id, cmd.ChapterId, normLang, cmd.UserId, ct);
            if (!requests.IsSuccess)
                return Result<PageTranslationReviewDto>.Failure(requests.ErrorMessage!, requests.ErrorCode);

            var note = EditionBalloonRequests.PageNote(cmd.Note, requests.Value!);
            try
            {
                review.Review(PageTranslationStatus.ReworkRequired, cmd.UserId, note);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                return Result<PageTranslationReviewDto>.Failure(ex.Message, ResultErrorCodes.Conflict);
            }

            _db.EditionBalloonChangeRequests.AddRange(requests.Value!);

            if (edition.Status == EditionStatus.EditorApproved)
            {
                edition.ReviewReject(note);
            }
        }
        else
        {
            return Result<PageTranslationReviewDto>.Failure("Hành động thẩm định không hợp lệ.", ResultErrorCodes.Validation);
        }

        await _db.SaveChangesAsync(ct);

        var reviewer = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == cmd.UserId, ct);
        return Result<PageTranslationReviewDto>.Success(PageTranslationReviewMapping.ToDto(
            review, review.SubmittedByUser?.FullName, reviewer?.FullName));
    }
}

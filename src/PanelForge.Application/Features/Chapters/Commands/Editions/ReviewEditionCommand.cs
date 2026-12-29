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
/// BR-34: Editor thẩm định bản dịch của ấn bản ngôn ngữ.
/// Luật 4 mắt (BR-06): Editor thẩm định phải khác với người dịch (TranslatorUserId).
/// IMP-8.5: yêu cầu sửa phải chỉ ra từng bóng cần sửa, mỗi bóng một nhận xét; chỉ trang có bóng bị chỉ ra mới trả sửa.
/// </summary>
public sealed record ReviewEditionCommand(
    Guid ChapterId,
    string LanguageCode,
    Guid UserId,
    ReviewEditionAction Action,
    string? Comment = null,
    IReadOnlyList<EditionBalloonRequestItem>? Balloons = null
) : IRequest<Result<ChapterEditionDto>>;

public sealed class ReviewEditionCommandHandler
    : IRequestHandler<ReviewEditionCommand, Result<ChapterEditionDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IPageRepository _pages;

    public ReviewEditionCommandHandler(IPanelForgeDbContext db, IPageRepository pages)
    {
        _db = db;
        _pages = pages;
    }

    public async Task<Result<ChapterEditionDto>> Handle(
        ReviewEditionCommand cmd, CancellationToken ct)
    {
        var normLang = ContentLanguages.Normalize(cmd.LanguageCode);
        if (normLang is null)
            return Result<ChapterEditionDto>.Failure($"Mã ngôn ngữ '{cmd.LanguageCode}' không hợp lệ.", ResultErrorCodes.Validation);

        var edition = await _db.ChapterEditions
            .Include(e => e.TranslatorUser)
            .FirstOrDefaultAsync(e => e.ChapterId == cmd.ChapterId && e.LanguageCode == normLang, ct);

        if (edition is null)
            return Result<ChapterEditionDto>.Failure($"Chương này chưa có bản dịch '{normLang}' hoặc bản dịch không tồn tại.", ResultErrorCodes.NotFound);

        if (edition.Status != EditionStatus.InReview)
            return Result<ChapterEditionDto>.Failure(
                $"Ấn bản '{normLang}' đang ở trạng thái {edition.Status}, chỉ có thể thẩm định khi ở trạng thái InReview.",
                ResultErrorCodes.Conflict);

        // Luật 4 mắt (BR-06): Editor thẩm định phải khác với người dịch
        if (edition.TranslatorUserId == cmd.UserId || edition.AssigneeUserId == cmd.UserId
            || await _db.PageTranslationReviews.AnyAsync(r => r.EditionId == edition.Id && r.AssigneeUserId == cmd.UserId, ct))
            return Result<ChapterEditionDto>.Failure(
                "Bạn đã dịch bản này nên không tự duyệt được. Nhờ một Editor khác duyệt.",
                ResultErrorCodes.Forbidden);

        var pageIds = await _db.Pages.Where(p => p.ChapterId == cmd.ChapterId).Select(p => p.Id).ToListAsync(ct);
        var existingReviews = await _db.PageTranslationReviews
            .Where(r => r.EditionId == edition.Id)
            .ToDictionaryAsync(r => r.PageId, ct);

        if (cmd.Action == ReviewEditionAction.Approve)
        {
            var submittedReviews = pageIds.Select(pageId => existingReviews.GetValueOrDefault(pageId))
                .OfType<PageTranslationReview>()
                .Where(review => review.Status == PageTranslationStatus.Submitted)
                .ToList();
            foreach (var review in submittedReviews)
            {
                if (review.SubmittedLayerFingerprint is not { } fingerprint) continue;
                var page = await _pages.GetAsync(review.PageId, ct);
                if (page is null || EditionWorkGuard.TranslationLayerFingerprint(page, normLang) != fingerprint)
                    return Result<ChapterEditionDto>.Failure(
                        "Một lớp dịch đã thay đổi sau lần nộp. Cần nộp lại trang trước khi duyệt ấn bản.", ResultErrorCodes.Conflict);
            }

            foreach (var review in submittedReviews)
                review.Review(PageTranslationStatus.Approved, cmd.UserId, "Editor approved whole edition");

            // Chỉ gọi edition.ReviewApprove() (lên EditorApproved) khi 100% trang Approved;
            // còn trang chưa duyệt thì chỉ duyệt các trang Submitted, ấn bản giữ InReview.
            var allPagesApproved = pageIds.Count > 0 && pageIds.All(pid =>
                existingReviews.TryGetValue(pid, out var r) && r.Status == PageTranslationStatus.Approved);

            if (allPagesApproved)
            {
                edition.ReviewApprove();
            }
        }
        else if (cmd.Action == ReviewEditionAction.RequestChange)
        {
            var requests = await EditionBalloonRequests.BuildAsync(
                _pages, cmd.Balloons, pageIds, edition.Id, cmd.ChapterId, normLang, cmd.UserId, ct);
            if (!requests.IsSuccess)
                return Result<ChapterEditionDto>.Failure(requests.ErrorMessage!, requests.ErrorCode);

            var flaggedPages = requests.Value!.GroupBy(r => r.PageId).ToList();
            if (flaggedPages.Any(g => !existingReviews.TryGetValue(g.Key, out var r) || r.Status != PageTranslationStatus.Submitted))
                return Result<ChapterEditionDto>.Failure(
                    "Chỉ yêu cầu sửa được bóng trên trang đang chờ duyệt (Submitted).", ResultErrorCodes.Conflict);

            var overall = string.IsNullOrWhiteSpace(cmd.Comment) ? null : cmd.Comment.Trim();
            foreach (var pageGroup in flaggedPages)
                existingReviews[pageGroup.Key].Review(
                    PageTranslationStatus.ReworkRequired, cmd.UserId, EditionBalloonRequests.PageNote(overall, pageGroup));

            _db.EditionBalloonChangeRequests.AddRange(requests.Value!);

            // Nhận xét lưu trên ấn bản (người được giao thấy ở màn dịch); ấn bản dịch không gắn ô lưới nên không tạo ChangeRequest.
            edition.ReviewReject(overall ?? $"{requests.Value!.Count} bóng cần sửa.");
        }
        else
        {
            return Result<ChapterEditionDto>.Failure("Hành động thẩm định không hợp lệ.", ResultErrorCodes.Validation);
        }

        await _db.SaveChangesAsync(ct);
        var originalLanguage = await ChapterEditionMapping.OriginalLanguageAsync(_db, cmd.ChapterId, ct);
        return Result<ChapterEditionDto>.Success(ChapterEditionMapping.ToDto(
            edition, edition.TranslatorUser?.FullName, originalLanguage: originalLanguage));
    }
}

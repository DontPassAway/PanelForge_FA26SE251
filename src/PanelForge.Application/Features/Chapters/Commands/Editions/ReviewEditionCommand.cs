using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>
/// BR-34: Editor thẩm định bản dịch của ấn bản ngôn ngữ.
/// Luật 4 mắt (BR-06): Editor thẩm định phải khác với người dịch (TranslatorUserId).
/// </summary>
public sealed record ReviewEditionCommand(
    Guid ChapterId,
    string LanguageCode,
    Guid UserId,
    ReviewEditionAction Action,
    string? Comment = null
) : IRequest<Result<ChapterEditionDto>>;

public sealed class ReviewEditionCommandHandler
    : IRequestHandler<ReviewEditionCommand, Result<ChapterEditionDto>>
{
    private readonly IPanelForgeDbContext _db;

    public ReviewEditionCommandHandler(IPanelForgeDbContext db) => _db = db;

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
            return Result<ChapterEditionDto>.Failure($"Ấn bản '{normLang}' của chương {cmd.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);

        if (edition.Status != EditionStatus.InReview)
            return Result<ChapterEditionDto>.Failure(
                $"Ấn bản '{normLang}' đang ở trạng thái {edition.Status}, chỉ có thể thẩm định khi ở trạng thái InReview.",
                ResultErrorCodes.Conflict);

        // Luật 4 mắt (BR-06): Editor thẩm định phải khác với người dịch
        if (edition.TranslatorUserId == cmd.UserId || edition.AssigneeUserId == cmd.UserId
            || await _db.PageTranslationReviews.AnyAsync(r => r.EditionId == edition.Id && r.AssigneeUserId == cmd.UserId, ct))
            return Result<ChapterEditionDto>.Failure(
                "Quy tắc 4 mắt (BR-06): Editor thẩm định bản dịch phải khác với người dịch.",
                ResultErrorCodes.Forbidden);

        var pageIds = await _db.Pages.Where(p => p.ChapterId == cmd.ChapterId).Select(p => p.Id).ToListAsync(ct);
        var existingReviews = await _db.PageTranslationReviews
            .Where(r => r.EditionId == edition.Id)
            .ToDictionaryAsync(r => r.PageId, ct);

        if (cmd.Action == ReviewEditionAction.Approve)
        {
            foreach (var pageId in pageIds)
            {
                if (!existingReviews.TryGetValue(pageId, out var review))
                    continue; // Luồng cũ Approve không đánh Approved trang chưa từng nộp/chưa qua Gate 2 (để nguyên trạng thái)

                if (review.Status == PageTranslationStatus.Submitted)
                {
                    review.Review(PageTranslationStatus.Approved, cmd.UserId, "Editor approved whole edition");
                }
            }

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
            if (string.IsNullOrWhiteSpace(cmd.Comment))
                return Result<ChapterEditionDto>.Failure("Yêu cầu sửa bản dịch bắt buộc phải có nhận xét.", ResultErrorCodes.Validation);

            foreach (var pageId in pageIds)
            {
                if (existingReviews.TryGetValue(pageId, out var review) && review.Status == PageTranslationStatus.Submitted)
                {
                    review.Review(PageTranslationStatus.ReworkRequired, cmd.UserId, cmd.Comment.Trim());
                }
            }

            // Nhận xét luôn lưu trên ấn bản (người được giao thấy ở màn dịch). Ấn bản dịch không gắn việc trên lưới, nên
            // ChangeRequest (assignment_id bắt buộc) chỉ tạo thêm khi người dịch có Assignment trong chương.
            var responsibleUserId = edition.AssigneeUserId ?? edition.TranslatorUserId ?? cmd.UserId;
            var assignmentId = await _db.Assignments.AsNoTracking()
                .Where(a => a.ChapterId == cmd.ChapterId && a.AssigneeUserId == responsibleUserId)
                .OrderByDescending(a => a.CreatedAt)
                .Select(a => (Guid?)a.Id)
                .FirstOrDefaultAsync(ct);

            edition.ReviewReject(cmd.Comment);

            if (assignmentId is { } aid)
                _db.ChangeRequests.Add(ChangeRequest.Create(
                    assignmentId: aid,
                    chapterId: cmd.ChapterId,
                    submissionId: null,
                    responsibleUserId: responsibleUserId,
                    createdByUserId: cmd.UserId,
                    description: $"[Bản dịch {normLang}] {cmd.Comment.Trim()}",
                    languageCode: normLang));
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

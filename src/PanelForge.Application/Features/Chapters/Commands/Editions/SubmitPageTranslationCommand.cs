using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.SeriesMembers.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>
/// TASK-10.6: Letterer được giao ấn bản nộp bản dịch của một trang để Editor thẩm định cuốn chiếu.
/// Điều kiện: Editor đã duyệt Pencil và Letterer Original đã nộp trang. Bóng cần có disposition hợp lệ và không tràn chữ cứng.
/// </summary>
public sealed record SubmitPageTranslationCommand(
    Guid ChapterId,
    string LanguageCode,
    Guid PageId,
    Guid UserId
) : IRequest<Result<PageTranslationReviewDto>>;

public sealed class SubmitPageTranslationCommandHandler
    : IRequestHandler<SubmitPageTranslationCommand, Result<PageTranslationReviewDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IPageRepository _pages;

    public SubmitPageTranslationCommandHandler(IPanelForgeDbContext db, IPageRepository pages)
    {
        _db = db;
        _pages = pages;
    }

    public async Task<Result<PageTranslationReviewDto>> Handle(
        SubmitPageTranslationCommand cmd, CancellationToken ct)
    {
        var loaded = await EditionWorkGuard.LoadAsync(_db, cmd.ChapterId, cmd.LanguageCode, ct);
        if (!loaded.IsSuccess)
            return Result<PageTranslationReviewDto>.Failure(loaded.ErrorMessage!, loaded.ErrorCode);

        var (chapter, workspaceId, normLang, edition) = loaded.Value!;

        if (!edition.IsOpened)
            return Result<PageTranslationReviewDto>.Failure(
                $"Ấn bản '{normLang}' chưa được Producer mở cho chương này.",
                ResultErrorCodes.Conflict);

        if (edition.Status != EditionStatus.Draft && edition.Status != EditionStatus.InReview)
            return Result<PageTranslationReviewDto>.Failure(
                $"Ấn bản '{normLang}' đang ở trạng thái {edition.Status}, không thể nộp bản dịch.",
                ResultErrorCodes.Conflict);

        // Quyết định 4 + 11: Chỉ Letterer được giao dịch trang này mới nộp trang
        if (await EditionWorkGuard.PageTranslatorAsync(_db, edition, cmd.PageId, ct) != cmd.UserId)
            return Result<PageTranslationReviewDto>.Failure(
                "Chỉ người được giao dịch trang này mới có quyền nộp trang.",
                ResultErrorCodes.Forbidden);

        var role = await SeriesRoles.RoleOfAsync(_db, workspaceId, chapter.SeriesId, cmd.UserId, ct);
        if (role != WorkspaceRole.Letterer)
            return Result<PageTranslationReviewDto>.Failure(
                "Người nộp bản dịch phải là Letterer của Series.",
                ResultErrorCodes.Forbidden);

        var page = await _db.Pages.FirstOrDefaultAsync(p => p.Id == cmd.PageId && p.ChapterId == cmd.ChapterId, ct);
        if (page is null)
            return Result<PageTranslationReviewDto>.Failure(
                $"Trang {cmd.PageId} không tồn tại trong chương này.",
                ResultErrorCodes.NotFound);

        var locks = await EditionWorkGuard.PageTranslationLocksAsync(_db, chapter, [page.Id], ct);
        if (locks[page.Id] is { } reason)
            return Result<PageTranslationReviewDto>.Failure(EditionWorkGuard.TranslationLockMessage(reason), ResultErrorCodes.Conflict);

        var pageAgg = await _pages.GetAsync(cmd.PageId, ct);
        if (pageAgg is null)
            return Result<PageTranslationReviewDto>.Failure(
                "Không đọc được dữ liệu trang.",
                ResultErrorCodes.NotFound);

        var dialoguePages = await EditionWorkGuard.PagesWithScriptDialogueAsync(_db, chapter.Id, ct);
        if (EditionWorkGuard.IsMissingDialogueBalloons(pageAgg, dialoguePages.Contains(page.Id)))
            return Result<PageTranslationReviewDto>.Failure(
                $"Kịch bản trang {page.PageNumber} có thoại nhưng chưa đặt bóng thoại gốc.", ResultErrorCodes.Conflict);

        // Rẽ nhánh lớp dịch nếu trang đủ điều kiện và chưa có lớp riêng.
        pageAgg = await EditionWorkGuard.EnsurePageTranslationLayerAsync(_pages, pageAgg, normLang, cmd.UserId, ct);

        // AC #2: Kiểm tra bóng thoại đầy đủ, không Stale, không tràn chữ cứng
        var validation = EditionWorkGuard.ValidatePageSubmission(pageAgg, normLang, chapter.Series.ReadingDirection,
            page.PageNumber, dialoguePages.Contains(page.Id), await SfxGloss.ZonesAsync(_db, page.Id, ct));
        if (!validation.IsSuccess)
            return Result<PageTranslationReviewDto>.Failure(validation.ErrorMessage!, validation.ErrorCode);

        var review = await _db.PageTranslationReviews
            .FirstOrDefaultAsync(r => r.EditionId == edition.Id && r.PageId == cmd.PageId, ct);

        if (review is null)
        {
            review = PageTranslationReview.Create(edition.Id, chapter.Id, cmd.PageId, normLang);
            _db.PageTranslationReviews.Add(review);
        }

        try
        {
            review.Submit(cmd.UserId);
        }
        catch (InvalidOperationException ex)
        {
            return Result<PageTranslationReviewDto>.Failure(ex.Message, ResultErrorCodes.Conflict);
        }

        // IMP-8.5: nộp lại trang = đã xử lý các bóng Editor yêu cầu sửa; giữ hàng để còn lịch sử.
        var openRequests = await _db.EditionBalloonChangeRequests
            .Where(r => r.EditionId == edition.Id && r.PageId == cmd.PageId && r.ResolvedAt == null)
            .ToListAsync(ct);
        foreach (var request in openRequests)
            request.Resolve(cmd.UserId);

        // Edition Draft → InReview khi trang đầu được nộp
        if (edition.Status == EditionStatus.Draft)
        {
            edition.SubmitTranslation(cmd.UserId);
        }

        await _db.SaveChangesAsync(ct);

        var submitter = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == cmd.UserId, ct);
        return Result<PageTranslationReviewDto>.Success(PageTranslationReviewMapping.ToDto(review, submitter?.FullName));
    }
}

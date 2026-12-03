using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.CanvasElements.Common;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>
/// BR-34: người được giao nộp ấn bản dịch để Editor thẩm định.
/// Điều kiện: ấn bản đã được Producer mở, người nộp là người được giao (hoặc Producer), chương gốc đã duyệt khóa,
/// mọi bóng trên lớp bản dịch có chữ và không còn cảnh báo tràn chữ chưa xác nhận (BR-20).
/// </summary>
public sealed record SubmitEditionTranslationCommand(
    Guid ChapterId,
    string LanguageCode,
    Guid UserId
) : IRequest<Result<ChapterEditionDto>>;

public sealed class SubmitEditionTranslationCommandHandler
    : IRequestHandler<SubmitEditionTranslationCommand, Result<ChapterEditionDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IPageRepository _pages;

    public SubmitEditionTranslationCommandHandler(IPanelForgeDbContext db, IPageRepository pages)
    {
        _db = db;
        _pages = pages;
    }

    public async Task<Result<ChapterEditionDto>> Handle(
        SubmitEditionTranslationCommand cmd, CancellationToken ct)
    {
        var chapter = await _db.Chapters.Include(c => c.Series).FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null)
            return Result<ChapterEditionDto>.Failure($"Chương {cmd.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);

        if (chapter.Status != ChapterStatus.ChapterApproved && chapter.Status != ChapterStatus.HandedOffAndPublished)
            return Result<ChapterEditionDto>.Failure(
                "Chương gốc phải được Producer duyệt khóa (ChapterApproved) thì mới nộp cả ấn bản dịch (BR-34).",
                ResultErrorCodes.Conflict);

        // Ấn bản đã mở, đang Draft; nộp cả ấn bản chỉ dành cho người phụ trách chính
        var guard = await EditionWorkGuard.ForEditableEditionAsync(_db, cmd.ChapterId, cmd.LanguageCode, ct);
        if (!guard.IsSuccess)
            return Result<ChapterEditionDto>.Failure(guard.ErrorMessage!, guard.ErrorCode);
        var (_, _, normLang, edition) = guard.Value!;
        if (edition.AssigneeUserId != cmd.UserId)
            return Result<ChapterEditionDto>.Failure(
                "Chỉ người phụ trách chính của ấn bản mới nộp được cả ấn bản.", ResultErrorCodes.Forbidden);

        if (edition.Status != EditionStatus.Draft)
        {
            return Result<ChapterEditionDto>.Failure(
                $"Ấn bản '{normLang}' đang ở trạng thái {edition.Status}, chỉ nộp được khi ở Draft.",
                ResultErrorCodes.Conflict);
        }

        // Mọi bóng trên lớp bản dịch phải có chữ, và không còn tràn chữ chưa xác nhận (BR-20)
        var pages = await _db.Pages.Where(p => p.ChapterId == cmd.ChapterId).OrderBy(p => p.PageNumber).ToListAsync(ct);
        var dialoguePages = await EditionWorkGuard.PagesWithScriptDialogueAsync(_db, cmd.ChapterId, ct);

        foreach (var p in pages)
        {
            var pageAgg = await _pages.GetAsync(p.Id, ct);
            if (pageAgg is null)
                return Result<ChapterEditionDto>.Failure($"Không đọc được dữ liệu trang {p.PageNumber}.", ResultErrorCodes.Conflict);

            var validation = EditionWorkGuard.ValidatePageSubmission(pageAgg, normLang, chapter.Series.ReadingDirection,
                p.PageNumber, dialoguePages.Contains(p.Id), await SfxGloss.ZonesAsync(_db, p.Id, ct));
            if (!validation.IsSuccess)
            {
                return Result<ChapterEditionDto>.Failure($"Chưa đủ bản dịch: {validation.ErrorMessage}", validation.ErrorCode);
            }
        }

        edition.SubmitTranslation(cmd.UserId);

        var existingReviews = await _db.PageTranslationReviews
            .Where(r => r.EditionId == edition.Id)
            .ToDictionaryAsync(r => r.PageId, ct);

        foreach (var p in pages)
        {
            if (!existingReviews.TryGetValue(p.Id, out var review))
            {
                review = PageTranslationReview.Create(edition.Id, chapter.Id, p.Id, normLang);
                _db.PageTranslationReviews.Add(review);
            }
            if (review.Status != PageTranslationStatus.Submitted && review.Status != PageTranslationStatus.Approved)
            {
                review.Submit(cmd.UserId);
            }
        }

        await _db.SaveChangesAsync(ct);

        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == cmd.UserId, ct);
        return Result<ChapterEditionDto>.Success(ChapterEditionMapping.ToDto(
            edition, user?.FullName, originalLanguage: chapter.Series.OriginalLanguage));
    }
}

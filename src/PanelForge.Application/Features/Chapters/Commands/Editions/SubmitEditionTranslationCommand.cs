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

        // Ấn bản đã mở, đang Draft; chỉ người được giao (hoặc Producer) nộp
        var guard = await EditionWorkGuard.ForWriteAsync(_db, cmd.ChapterId, cmd.LanguageCode, cmd.UserId, ct);
        if (!guard.IsSuccess)
            return Result<ChapterEditionDto>.Failure(guard.ErrorMessage!, guard.ErrorCode);
        var (_, _, normLang, edition) = guard.Value!;

        // Mọi bóng trên lớp bản dịch phải có chữ, và không còn tràn chữ chưa xác nhận (BR-20)
        var pages = await _db.Pages.Where(p => p.ChapterId == cmd.ChapterId).OrderBy(p => p.PageNumber).ToListAsync(ct);
        var missingBalloons = new List<string>();

        foreach (var p in pages)
        {
            var pageAgg = await _pages.GetAsync(p.Id, ct);
            if (pageAgg is null) continue;

            foreach (var e in pageAgg.ActiveTranslationLayer(normLang).Where(e => string.IsNullOrWhiteSpace(e.Content)))
                missingBalloons.Add($"Trang {p.PageNumber} (Element {e.ElementId})");

            var unacked = EditionWorkGuard.LayerWarnings(pageAgg, normLang, chapter.Series.ReadingDirection)
                .Count(w => w.Code == LetteringWarningRules.TextOverflow && !w.Acknowledged);
            if (unacked > 0)
            {
                return Result<ChapterEditionDto>.Failure(
                    $"Trang {p.PageNumber} còn {unacked} cảnh báo tràn chữ chưa xác nhận kèm lý do cho ngôn ngữ '{normLang}' (BR-20).",
                    ResultErrorCodes.Conflict);
            }
        }

        if (missingBalloons.Count > 0)
        {
            return Result<ChapterEditionDto>.Failure(
                $"Chưa đủ bản dịch cho mọi bóng thoại của chương. Còn thiếu {missingBalloons.Count} bóng thoại: {string.Join(", ", missingBalloons)}.",
                ResultErrorCodes.Conflict);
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
        return Result<ChapterEditionDto>.Success(ChapterEditionMapping.ToDto(edition, user?.FullName));
    }
}

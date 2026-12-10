using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.HandOffChapter;

/// <summary>
/// Producer bàn giao chương đã nghiệm thu (Gate 3) sang cho Publisher để phát hành (POST /api/chapters/{id}/hand-off).
/// Bàn giao chương = bàn giao ấn bản ngôn ngữ gốc; các ấn bản dịch bàn giao riêng.
/// </summary>
public sealed record HandOffChapterCommand(Guid ChapterId, Guid ProducerUserId) : IRequest<Result<ChapterReviewDto>>;

public sealed class HandOffChapterCommandHandler : IRequestHandler<HandOffChapterCommand, Result<ChapterReviewDto>>
{
    private readonly IPanelForgeDbContext _db;

    public HandOffChapterCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<ChapterReviewDto>> Handle(HandOffChapterCommand cmd, CancellationToken ct)
    {
        var loaded = await ChapterReviewRules.LoadAsync(_db, cmd.ChapterId, ChapterStatus.ChapterApproved, ct);
        if (!loaded.IsSuccess)
            return Result<ChapterReviewDto>.Failure(loaded.ErrorMessage!, loaded.ErrorCode);

        var (chapter, workspaceId) = loaded.Value;

        if (chapter.IsHandedOff)
            return Result<ChapterReviewDto>.Failure("Chương đã được bàn giao trước đó.", ResultErrorCodes.Conflict);

        var review = await HandOffOriginalAsync(_db, chapter, workspaceId, cmd.ProducerUserId, ct);
        await _db.SaveChangesAsync(ct);
        return Result<ChapterReviewDto>.Success(ChapterReviewDto.From(review));
    }

    /// <summary>Đánh dấu chương và ấn bản gốc cùng đã bàn giao, ghi lịch sử và báo Publisher. Không lưu.</summary>
    internal static async Task<ChapterReview> HandOffOriginalAsync(
        IPanelForgeDbContext db, Chapter chapter, Guid workspaceId, Guid producerUserId, CancellationToken ct)
    {
        chapter.HandOff(producerUserId);
        chapter.UpdatedBy = producerUserId.ToString();

        var originalLanguage = await ChapterEditionMapping.OriginalLanguageAsync(db, chapter.Id, ct);
        var normOriginal = ContentLanguages.Normalize(originalLanguage) ?? ContentLanguages.Original;
        var originalEdition = await db.ChapterEditions
            .FirstOrDefaultAsync(e => e.ChapterId == chapter.Id && e.LanguageCode == normOriginal, ct);
        if (originalEdition?.Status == EditionStatus.Approved)
            originalEdition.HandOver(producerUserId);

        var review = ChapterReview.Create(
            chapter.Id,
            ChapterReviewAction.ProducerHandedOff,
            producerUserId,
            chapter.VersionVector,
            comment: "Producer bàn giao chương cho Publisher");
        db.ChapterReviews.Add(review);

        await PublisherHandoverNotifier.NotifyAsync(
            db, chapter, workspaceId, producerUserId, "Producer đã bàn giao chương để phát hành", ct);
        return review;
    }
}

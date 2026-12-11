using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.PublishChapter;

/// <summary>
/// Họp tuần 5 / V2.6: Publisher kiểm tra và phát hành chương đã được Producer bàn giao (ChapterApproved + IsHandedOff → HandedOffAndPublished);
/// <c>PublishedAt</c> = giờ lên lịch (bỏ trống = ngay), Reader chỉ thấy từ lúc đó. HandedOffAndPublished là bản cuối (BR-24).
/// </summary>
public sealed record PublishChapterCommand(Guid ChapterId, Guid UserId, DateTime? PublishAt) : IRequest<Result<ChapterReviewDto>>;

public sealed class PublishChapterCommandHandler : IRequestHandler<PublishChapterCommand, Result<ChapterReviewDto>>
{
    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(1);

    private readonly IPanelForgeDbContext _db;

    public PublishChapterCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<ChapterReviewDto>> Handle(PublishChapterCommand cmd, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var publishAt = cmd.PublishAt?.ToUniversalTime() ?? now;
        if (publishAt < now - ClockSkew)
            return Result<ChapterReviewDto>.Failure("Thời điểm phát hành không được ở quá khứ.", ResultErrorCodes.Validation);

        var loaded = await ChapterReviewRules.LoadAsync(_db, cmd.ChapterId, ChapterStatus.ChapterApproved, ct);
        if (!loaded.IsSuccess)
            return Result<ChapterReviewDto>.Failure(loaded.ErrorMessage!, loaded.ErrorCode);

        var (chapter, workspaceId) = loaded.Value;

        if (!chapter.IsHandedOff)
            return Result<ChapterReviewDto>.Failure("Chương chưa được Producer bàn giao cho Publisher.", ResultErrorCodes.Conflict);

        // BR-34: Ấn bản ngôn ngữ gốc chuyển sang Published — D4: phải đã cấu hình Free/Trả phí hợp lệ.
        var series = await _db.Series.AsNoTracking().FirstOrDefaultAsync(s => s.Id == chapter.SeriesId, ct);
        var origLang = series?.OriginalLanguage ?? ContentLanguages.Original;
        var origEdition = await _db.ChapterEditions.FirstOrDefaultAsync(e => e.ChapterId == chapter.Id && e.LanguageCode == origLang, ct);
        if (origEdition is null)
            return Result<ChapterReviewDto>.Failure(
                $"Chương chưa có ấn bản ngôn ngữ gốc '{origLang}' để phát hành.", ResultErrorCodes.Conflict);
        var pageCount = await _db.Pages.CountAsync(p => p.ChapterId == chapter.Id, ct);
        if (EditionMonetizationGate.PublishBlocker(origEdition, pageCount) is { } blocker)
            return Result<ChapterReviewDto>.Failure(blocker, ResultErrorCodes.Conflict);

        chapter.Publish(publishAt);
        chapter.UpdatedBy = cmd.UserId.ToString();
        origEdition.Publish(publishAt);

        var review = ChapterReview.Create(
            chapter.Id, ChapterReviewAction.PublisherPublished, cmd.UserId, chapter.VersionVector, scheduledAt: publishAt);
        _db.ChapterReviews.Add(review);

        foreach (var producerId in await ChapterReviewRules.MemberIdsAsync(_db, workspaceId, WorkspaceRole.Producer, cmd.UserId, ct))
            _db.Notifications.Add(ChapterReviewRules.Notify(
                producerId, NotificationType.ChapterPublished, "Publisher đã duyệt và lên lịch phát hành", chapter,
                $"phát hành lúc {publishAt:yyyy-MM-dd HH:mm} UTC"));

        await _db.SaveChangesAsync(ct);
        return Result<ChapterReviewDto>.Success(ChapterReviewDto.From(review));
    }
}

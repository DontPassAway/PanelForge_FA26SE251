using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Commands.HandOffChapter;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>
/// IMP-6.1: Producer bàn giao một ấn bản (chương + ngôn ngữ) cho Publisher. Ấn bản gốc đi cùng bàn giao chương.
/// Ấn bản dịch cần: chương gốc ChapterApproved, Producer đã nghiệm thu ấn bản, mọi trang dịch đã duyệt và không còn cờ
/// cần soát lại sau ReopenChapter. Không cần bàn giao bản gốc trước. Gọi lại khi đã bàn giao trả 200 với cùng kết quả.
/// </summary>
public sealed record HandOverEditionCommand(Guid ChapterId, string LanguageCode, Guid ProducerUserId)
    : IRequest<Result<ChapterEditionDto>>;

public sealed class HandOverEditionCommandHandler : IRequestHandler<HandOverEditionCommand, Result<ChapterEditionDto>>
{
    private readonly IPanelForgeDbContext _db;

    public HandOverEditionCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<ChapterEditionDto>> Handle(HandOverEditionCommand cmd, CancellationToken ct)
    {
        var chapter = await _db.Chapters.Include(c => c.Series).FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null)
            return Failure($"Chương {cmd.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);

        var normLang = ContentLanguages.Normalize(cmd.LanguageCode);
        if (normLang is null)
            return Failure($"Mã ngôn ngữ '{cmd.LanguageCode}' không hợp lệ.", ResultErrorCodes.Validation);

        var edition = await _db.ChapterEditions
            .Include(e => e.TranslatorUser)
            .FirstOrDefaultAsync(e => e.ChapterId == chapter.Id && e.LanguageCode == normLang, ct);
        if (edition is null)
            return Failure($"Ấn bản '{normLang}' của chương {chapter.Id} không tồn tại.", ResultErrorCodes.NotFound);

        var originalLanguage = chapter.Series.OriginalLanguage;
        var isOriginal = normLang == ContentLanguages.Normalize(originalLanguage);

        if (edition.IsHandedOver && edition.Status is EditionStatus.Approved or EditionStatus.Published)
            return await SuccessAsync(edition, originalLanguage, ct);

        var blocker = isOriginal
            ? OriginalBlocker(chapter, edition)
            : await TranslationBlockerAsync(chapter, edition, ct);
        if (blocker is not null)
            return Failure(blocker, ResultErrorCodes.Conflict);

        if (isOriginal && !chapter.IsHandedOff)
        {
            await HandOffChapterCommandHandler.HandOffOriginalAsync(_db, chapter, chapter.Series.WorkspaceId, cmd.ProducerUserId, ct);
        }
        else
        {
            edition.HandOver(cmd.ProducerUserId);
            _db.ChapterReviews.Add(ChapterReview.Create(
                chapter.Id, ChapterReviewAction.ProducerHandedOff, cmd.ProducerUserId, chapter.VersionVector,
                $"Producer bàn giao ấn bản [{normLang}] cho Publisher"));
            await PublisherHandoverNotifier.NotifyAsync(
                _db, chapter, chapter.Series.WorkspaceId, cmd.ProducerUserId,
                $"Producer đã bàn giao ấn bản [{normLang}] để phát hành", ct);
        }

        await _db.SaveChangesAsync(ct);
        return await SuccessAsync(edition, originalLanguage, ct);
    }

    private static string? OriginalBlocker(Chapter chapter, ChapterEdition edition)
    {
        if (chapter.Status != ChapterStatus.ChapterApproved)
            return $"Chương đang ở trạng thái {chapter.Status}, chỉ bàn giao được khi Producer đã duyệt chương (ChapterApproved).";
        return edition.Status == EditionStatus.Approved
            ? null
            : $"Ấn bản gốc '{edition.LanguageCode}' đang ở trạng thái {edition.Status}, chưa bàn giao được.";
    }

    private async Task<string?> TranslationBlockerAsync(Chapter chapter, ChapterEdition edition, CancellationToken ct)
    {
        if (chapter.Status is not (ChapterStatus.ChapterApproved or ChapterStatus.HandedOffAndPublished))
            return "Chương gốc phải được duyệt (ChapterApproved) trước khi bàn giao ấn bản dịch (BR-34).";
        if (edition.Status != EditionStatus.Approved)
            return $"Ấn bản '{edition.LanguageCode}' đang ở trạng thái {edition.Status}, chỉ bàn giao được khi Producer đã nghiệm thu (Approved).";
        if (edition.IsSourceOutdated)
            return $"Chương gốc đã được mở lại: ấn bản '{edition.LanguageCode}' cần soát và nghiệm thu lại trước khi bàn giao.";

        var pageIds = await _db.Pages.AsNoTracking().Where(p => p.ChapterId == chapter.Id).Select(p => p.Id).ToListAsync(ct);
        var approvedPages = await _db.PageTranslationReviews.CountAsync(r =>
            r.EditionId == edition.Id && pageIds.Contains(r.PageId) && r.Status == PageTranslationStatus.Approved, ct);
        return approvedPages < pageIds.Count
            ? $"Còn {pageIds.Count - approvedPages} trang của ấn bản '{edition.LanguageCode}' chưa được duyệt."
            : null;
    }

    private async Task<Result<ChapterEditionDto>> SuccessAsync(ChapterEdition edition, string originalLanguage, CancellationToken ct)
    {
        var approverName = edition.ApprovedById is { } approverId
            ? await _db.Users.AsNoTracking().Where(u => u.Id == approverId).Select(u => u.FullName).FirstOrDefaultAsync(ct)
            : null;
        return Result<ChapterEditionDto>.Success(ChapterEditionMapping.ToDto(
            edition, approvedByName: approverName, originalLanguage: originalLanguage));
    }

    private static Result<ChapterEditionDto> Failure(string message, string code) =>
        Result<ChapterEditionDto>.Failure(message, code);
}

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
/// IMP-6.2: Publisher trả lại một ấn bản đã bàn giao, chưa phát hành, kèm lý do bắt buộc. Chỉ ấn bản đó hết bàn giao
/// (ấn bản gốc kéo theo chương); ấn bản vẫn ở Approved để Producer sửa hoặc bàn giao lại. Producer được báo.
/// </summary>
public sealed record SendBackEditionCommand(Guid ChapterId, string LanguageCode, Guid PublisherUserId, string? Reason)
    : IRequest<Result<ChapterEditionDto>>;

public sealed class SendBackEditionCommandHandler : IRequestHandler<SendBackEditionCommand, Result<ChapterEditionDto>>
{
    private readonly IPanelForgeDbContext _db;

    public SendBackEditionCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<ChapterEditionDto>> Handle(SendBackEditionCommand cmd, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cmd.Reason))
            return Failure("Trả lại ấn bản bắt buộc có lý do.", ResultErrorCodes.Validation);

        var chapter = await _db.Chapters.Include(c => c.Series).FirstOrDefaultAsync(c => c.Id == cmd.ChapterId, ct);
        if (chapter is null)
            return Failure("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        var normLang = ContentLanguages.Normalize(cmd.LanguageCode);
        if (normLang is null)
            return Failure($"Mã ngôn ngữ '{cmd.LanguageCode}' không hợp lệ.", ResultErrorCodes.Validation);

        var edition = await _db.ChapterEditions
            .Include(e => e.TranslatorUser)
            .FirstOrDefaultAsync(e => e.ChapterId == chapter.Id && e.LanguageCode == normLang, ct);
        if (edition is null)
            return Failure($"Chương này chưa có bản dịch '{normLang}' hoặc bản dịch không tồn tại.", ResultErrorCodes.NotFound);

        if (!edition.IsHandedOver || edition.Status != EditionStatus.Approved)
            return Failure(
                $"Ấn bản '{normLang}' chưa được bàn giao hoặc đã phát hành / hẹn giờ, không trả lại được.",
                ResultErrorCodes.Conflict);

        var isOriginal = normLang == ContentLanguages.Normalize(chapter.Series.OriginalLanguage);
        if (isOriginal && chapter.Status != ChapterStatus.ChapterApproved)
            return Failure($"Chương đang ở trạng thái {chapter.Status}, không trả lại được.", ResultErrorCodes.Conflict);

        var handedOverBy = edition.HandedOverById;
        var reason = cmd.Reason.Trim();
        edition.SendBack(cmd.PublisherUserId, reason);
        if (isOriginal && chapter.IsHandedOff)
            chapter.RevokeHandOff();

        var review = ChapterReview.Create(
            chapter.Id, ChapterReviewAction.PublisherSentBack, cmd.PublisherUserId, chapter.VersionVector,
            $"Publisher trả lại ấn bản [{normLang}]: {reason}");
        _db.ChapterReviews.Add(review);

        var producerIds = await ChapterReviewRules.MemberIdsAsync(
            _db, chapter.Series.WorkspaceId, WorkspaceRole.Producer, cmd.PublisherUserId, ct);
        if (handedOverBy is { } producerId && producerId != cmd.PublisherUserId)
            producerIds.Add(producerId);
        foreach (var userId in producerIds.Distinct())
            _db.Notifications.Add(ChapterReviewRules.Notify(
                userId, NotificationType.EditionSentBack,
                $"Publisher trả lại ấn bản [{normLang}]", chapter, reason));

        await _db.SaveChangesAsync(ct);

        var approverName = edition.ApprovedById is { } approverId
            ? await _db.Users.AsNoTracking().Where(u => u.Id == approverId).Select(u => u.FullName).FirstOrDefaultAsync(ct)
            : null;
        return Result<ChapterEditionDto>.Success(ChapterEditionMapping.ToDto(
            edition, approvedByName: approverName, originalLanguage: chapter.Series.OriginalLanguage));
    }

    private static Result<ChapterEditionDto> Failure(string message, string code) =>
        Result<ChapterEditionDto>.Failure(message, code);
}

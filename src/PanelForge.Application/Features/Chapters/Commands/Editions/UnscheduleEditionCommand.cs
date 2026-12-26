using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>
/// GAP-01 / BR-34: Publisher hủy hẹn giờ của một ấn bản dịch chưa tới giờ lên Catalog → ấn bản về Approved.
/// Ấn bản đã lên Catalog không hủy được (D1). Ấn bản gốc theo lịch của chương, không hủy riêng ở đây.
/// </summary>
public sealed record UnscheduleEditionCommand(Guid ChapterId, string LanguageCode, Guid UserId)
    : IRequest<Result<ChapterEditionDto>>;

public sealed class UnscheduleEditionCommandHandler
    : IRequestHandler<UnscheduleEditionCommand, Result<ChapterEditionDto>>
{
    public const string AuditAction = "UNSCHEDULE_EDITION";

    private readonly IPanelForgeDbContext _db;

    public UnscheduleEditionCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<ChapterEditionDto>> Handle(UnscheduleEditionCommand cmd, CancellationToken ct)
    {
        var normLang = ContentLanguages.Normalize(cmd.LanguageCode);
        if (normLang is null)
            return Fail($"Mã ngôn ngữ '{cmd.LanguageCode}' không hợp lệ.", ResultErrorCodes.Validation);

        var chapter = await _db.Chapters.AsNoTracking()
            .Where(c => c.Id == cmd.ChapterId)
            .Select(c => new { c.Id, c.ChapterNumber, c.Series.WorkspaceId, c.Series.OriginalLanguage })
            .FirstOrDefaultAsync(ct);
        if (chapter is null)
            return Fail("Chương này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        if (normLang == ContentLanguages.Normalize(chapter.OriginalLanguage))
            return Fail(
                $"Ấn bản ngôn ngữ gốc '{normLang}' theo lịch phát hành của chương, không hủy hẹn giờ riêng.",
                ResultErrorCodes.Conflict);

        var edition = await _db.ChapterEditions
            .Include(e => e.TranslatorUser)
            .FirstOrDefaultAsync(e => e.ChapterId == cmd.ChapterId && e.LanguageCode == normLang && !e.IsDeleted, ct);
        if (edition is null)
            return Fail($"Chương này chưa có bản dịch '{normLang}' hoặc bản dịch không tồn tại.", ResultErrorCodes.NotFound);

        var now = DateTime.UtcNow;
        if (!edition.IsScheduledAt(now))
            return Fail(
                edition.Status == EditionStatus.Published
                    ? $"Ấn bản '{normLang}' đã lên Catalog, không hủy hẹn giờ được (D1)."
                    : $"Ấn bản '{normLang}' chưa được hẹn giờ phát hành.",
                ResultErrorCodes.Conflict);

        var scheduledAt = edition.PublishedAt;
        edition.Unschedule(now);

        _db.AuditLogs.Add(AuditLog.Create(
            action: AuditAction,
            entityName: nameof(ChapterEdition),
            entityId: edition.Id.ToString(),
            workspaceId: chapter.WorkspaceId,
            userId: cmd.UserId,
            changesJson: JsonSerializer.Serialize(new { language = normLang, scheduledPublishAt = scheduledAt }),
            details: $"Chương {chapter.ChapterNumber} [{normLang}]: hủy hẹn giờ phát hành lúc {scheduledAt:yyyy-MM-dd HH:mm} UTC"));

        await _db.SaveChangesAsync(ct);

        return Result<ChapterEditionDto>.Success(ChapterEditionMapping.ToDto(
            edition, edition.TranslatorUser?.FullName, originalLanguage: chapter.OriginalLanguage, utcNow: now));
    }

    private static Result<ChapterEditionDto> Fail(string message, string code) =>
        Result<ChapterEditionDto>.Failure(message, code);
}

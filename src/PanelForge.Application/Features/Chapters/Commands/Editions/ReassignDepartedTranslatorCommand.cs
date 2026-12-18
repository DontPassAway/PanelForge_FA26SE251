using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.SeriesMembers.Common;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>
/// UHC-P6: người dịch cũ không còn là thành viên, nên đổi được người cả khi ấn bản InReview hoặc trang đang chờ duyệt.
/// Người cũ còn hoạt động thì dùng <see cref="AssignEditionCommand"/> / <see cref="AssignEditionPagesCommand"/>.
/// </summary>
/// <param name="PageIds">null = cả ấn bản và mọi trang chưa duyệt người cũ được chia; có giá trị = chỉ các trang này.</param>
public sealed record ReassignDepartedTranslatorCommand(
    Guid ChapterId, string LanguageCode, Guid AssigneeUserId, Guid UserId, IReadOnlyList<Guid>? PageIds = null)
    : IRequest<Result<ChapterEditionDto>>;

public sealed class ReassignDepartedTranslatorCommandHandler(IPanelForgeDbContext db)
    : IRequestHandler<ReassignDepartedTranslatorCommand, Result<ChapterEditionDto>>
{
    public async Task<Result<ChapterEditionDto>> Handle(ReassignDepartedTranslatorCommand cmd, CancellationToken ct)
    {
        static Result<ChapterEditionDto> Fail(string msg, string? code) => Result<ChapterEditionDto>.Failure(msg, code);

        var loaded = await EditionWorkGuard.LoadAsync(db, cmd.ChapterId, cmd.LanguageCode, ct, allowPreProduction: true);
        if (!loaded.IsSuccess) return Fail(loaded.ErrorMessage!, loaded.ErrorCode);
        var ctx = loaded.Value!;
        var edition = ctx.Edition;

        if (!await EditionWorkGuard.IsSeriesProducerAsync(db, ctx.WorkspaceId, ctx.Chapter.SeriesId, cmd.UserId, ct))
            return Fail("Chỉ Producer đổi được người làm ấn bản dịch.", ResultErrorCodes.Forbidden);
        if (!edition.IsOpened || edition.Status is not (EditionStatus.Draft or EditionStatus.InReview))
            return Fail($"Ấn bản '{ctx.Language}' chưa mở hoặc đã duyệt xong, không giao lại được.", ResultErrorCodes.Conflict);

        var active = await SeriesRoles.ActiveUserIdsAsync(db, ctx.WorkspaceId, ctx.Chapter.SeriesId, ct);
        if (!active.Contains(cmd.AssigneeUserId))
            return Fail("Người nhận không phải thành viên đang hoạt động của Series.", ResultErrorCodes.Conflict);
        if (await EditionWorkGuard.AssigneeErrorAsync(db, ctx, cmd.AssigneeUserId, ct) is { } assigneeError)
            return Fail(assigneeError, ResultErrorCodes.Validation);

        var previous = edition.AssigneeUserId;
        List<PageTranslationReview> pages;
        if (cmd.PageIds is { } pageIds)
        {
            pages = await db.PageTranslationReviews.Where(r => r.EditionId == edition.Id && pageIds.Contains(r.PageId)).ToListAsync(ct);
            if (pages.Count == 0 || pages.Count != pageIds.Distinct().Count())
                return Fail("Có trang không thuộc ấn bản này.", ResultErrorCodes.NotFound);
            if (pages.Any(p => (p.AssigneeUserId ?? previous) is not { } holder || active.Contains(holder)))
                return Fail("Người dịch của trang vẫn đang trong đội ngũ. Dùng chia trang để đổi người.", ResultErrorCodes.Conflict);
            if (pages.Any(p => p.Status == PageTranslationStatus.Approved))
                return Fail("Trang đã duyệt, không đổi được người dịch.", ResultErrorCodes.Conflict);
        }
        else
        {
            if (previous is not { } holder || active.Contains(holder))
                return Fail("Người dịch vẫn đang trong đội ngũ. Dùng đổi người làm ấn bản.", ResultErrorCodes.Conflict);
            pages = await db.PageTranslationReviews.Where(r => r.EditionId == edition.Id && r.AssigneeUserId == holder
                                                              && r.Status != PageTranslationStatus.Approved).ToListAsync(ct);
            edition.TakeOver(cmd.AssigneeUserId);
        }

        var moved = pages.Select(p => new { p.PageId, From = p.AssigneeUserId ?? previous, Status = p.Status.ToString() }).ToList();
        foreach (var page in pages) page.TakeOver(cmd.AssigneeUserId);

        db.AuditLogs.Add(AuditLog.Create("REASSIGN_DEPARTED_TRANSLATOR", nameof(ChapterEdition), edition.Id.ToString(), ctx.WorkspaceId, cmd.UserId,
            changesJson: JsonSerializer.Serialize(new
            {
                EditionFrom = cmd.PageIds is null ? previous : null,
                To = cmd.AssigneeUserId,
                EditionStatus = edition.Status.ToString(),
                Pages = moved
            }),
            details: "Người dịch cũ đã rời đội ngũ."));
        db.Notifications.Add(EditionWorkGuard.AssignedNotification(ctx, cmd.AssigneeUserId));
        await db.SaveChangesAsync(ct);

        var holderName = await db.Users.AsNoTracking().Where(u => u.Id == edition.AssigneeUserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        return Result<ChapterEditionDto>.Success(ChapterEditionMapping.ToDto(
            edition, assigneeName: holderName, originalLanguage: ctx.Chapter.Series.OriginalLanguage));
    }
}

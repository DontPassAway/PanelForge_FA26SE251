using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>BR-34: Producer đổi người làm hoặc hạn nộp của ấn bản dịch đã mở (chỉ khi đang Draft).</summary>
public sealed record AssignEditionCommand(Guid ChapterId, string LanguageCode, Guid AssigneeUserId, Guid UserId, DateTime? DueDate = null)
    : IRequest<Result<ChapterEditionDto>>;

public sealed class AssignEditionCommandHandler : IRequestHandler<AssignEditionCommand, Result<ChapterEditionDto>>
{
    private readonly IPanelForgeDbContext _db;

    public AssignEditionCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<ChapterEditionDto>> Handle(AssignEditionCommand cmd, CancellationToken ct)
    {
        static Result<ChapterEditionDto> Fail(string msg, string? code) => Result<ChapterEditionDto>.Failure(msg, code);

        var loaded = await EditionWorkGuard.LoadAsync(_db, cmd.ChapterId, cmd.LanguageCode, ct, allowPreProduction: true);
        if (!loaded.IsSuccess) return Fail(loaded.ErrorMessage!, loaded.ErrorCode);
        var ctx = loaded.Value!;

        if (!await EditionWorkGuard.IsSeriesProducerAsync(_db, ctx.WorkspaceId, ctx.Chapter.SeriesId, cmd.UserId, ct))
            return Fail("Chỉ Producer đổi được người làm ấn bản dịch.", ResultErrorCodes.Forbidden);
        if (!ctx.Edition.IsOpened || ctx.Edition.Status != EditionStatus.Draft)
            return Fail($"Chỉ đổi người làm khi ấn bản '{ctx.Language}' đã mở và đang ở Draft.", ResultErrorCodes.Conflict);
        if (await EditionWorkGuard.AssigneeErrorAsync(_db, ctx, cmd.AssigneeUserId, cmd.UserId, ct) is { } assigneeError)
            return Fail(assigneeError.Message, assigneeError.Code);
        var due = cmd.DueDate?.ToUniversalTime();
        if (due is { } d && d < DateTime.UtcNow)
            return Fail("Hạn nộp bản dịch phải ở tương lai.", ResultErrorCodes.Validation);

        if (ctx.Edition.AssigneeUserId == cmd.AssigneeUserId && due.HasValue && due != ctx.Edition.DueDate)
        {
            ctx.Edition.Reassign(cmd.AssigneeUserId, due);
            await _db.SaveChangesAsync(ct);
        }
        else if (ctx.Edition.AssigneeUserId != cmd.AssigneeUserId)
        {
            var oldAssigneeId = ctx.Edition.AssigneeUserId;
            ctx.Edition.Reassign(cmd.AssigneeUserId, due);
            _db.Notifications.Add(EditionWorkGuard.AssignedNotification(ctx, cmd.AssigneeUserId));
            if (oldAssigneeId.HasValue && oldAssigneeId.Value != Guid.Empty && oldAssigneeId.Value != cmd.AssigneeUserId)
            {
                _db.Notifications.Add(EditionWorkGuard.UnassignedNotification(ctx, oldAssigneeId.Value));
            }
            await _db.SaveChangesAsync(ct);
        }

        var assigneeName = await _db.Users.AsNoTracking().Where(u => u.Id == cmd.AssigneeUserId)
            .Select(u => u.FullName).FirstOrDefaultAsync(ct);
        return Result<ChapterEditionDto>.Success(ChapterEditionMapping.ToDto(
            ctx.Edition, assigneeName: assigneeName, originalLanguage: ctx.Chapter.Series.OriginalLanguage));
    }
}

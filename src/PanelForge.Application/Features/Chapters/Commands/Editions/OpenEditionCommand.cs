using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>
/// BR-34: Producer có thể mở ấn bản trước khi trang sẵn sàng. Lớp dịch mở theo quyền từng trang.
/// </summary>
public sealed record OpenEditionCommand(Guid ChapterId, string LanguageCode, Guid AssigneeUserId, Guid UserId, DateTime? DueDate = null)
    : IRequest<Result<ChapterEditionDto>>;

public sealed class OpenEditionCommandHandler : IRequestHandler<OpenEditionCommand, Result<ChapterEditionDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IPageRepository _pages;

    public OpenEditionCommandHandler(IPanelForgeDbContext db, IPageRepository pages)
    {
        _db = db;
        _pages = pages;
    }

    public async Task<Result<ChapterEditionDto>> Handle(OpenEditionCommand cmd, CancellationToken ct)
    {
        static Result<ChapterEditionDto> Fail(string msg, string? code) => Result<ChapterEditionDto>.Failure(msg, code);

        var loaded = await EditionWorkGuard.LoadAsync(_db, cmd.ChapterId, cmd.LanguageCode, ct, allowPreProduction: true);
        if (!loaded.IsSuccess) return Fail(loaded.ErrorMessage!, loaded.ErrorCode);
        var ctx = loaded.Value!;

        if (!await EditionWorkGuard.IsSeriesProducerAsync(_db, ctx.WorkspaceId, ctx.Chapter.SeriesId, cmd.UserId, ct))
            return Fail("Chỉ Producer mở được ấn bản dịch.", ResultErrorCodes.Forbidden);
        if (ctx.Edition.IsOpened)
            return Fail($"Ấn bản '{ctx.Language}' đã được mở.", ResultErrorCodes.Conflict);
        if (ctx.Edition.Status != EditionStatus.Draft)
            return Fail($"Ấn bản '{ctx.Language}' đang ở trạng thái {ctx.Edition.Status}, không mở được.", ResultErrorCodes.Conflict);
        if (await EditionWorkGuard.AssigneeErrorAsync(_db, ctx, cmd.AssigneeUserId, ct) is { } assigneeError)
            return Fail(assigneeError, ResultErrorCodes.Validation);
        if (cmd.DueDate is { } due && due.ToUniversalTime() < DateTime.UtcNow)
            return Fail("Hạn nộp bản dịch phải ở tương lai.", ResultErrorCodes.Validation);

        // Bản gốc mà ấn bản rẽ nhánh: snapshot của ấn bản gốc (tạo khi Producer duyệt khóa chương)
        var original = ctx.Chapter.Series.OriginalLanguage;
        var baseSnapshotId = await _db.ChapterEditions.AsNoTracking()
            .Where(e => e.ChapterId == ctx.Chapter.Id && e.LanguageCode == original)
            .Select(e => e.CurrentSnapshotId).FirstOrDefaultAsync(ct);

        // Giữ cách khởi tạo từ bản gốc đã nghiệm thu. Ấn bản mở sớm rẽ nhánh khi sửa từng trang.
        if (ctx.Chapter.Status is ChapterStatus.ChapterApproved or ChapterStatus.HandedOffAndPublished)
        {
            var pageIds = await _db.Pages.AsNoTracking().Where(p => p.ChapterId == ctx.Chapter.Id && !p.IsDeleted)
                .Select(p => p.Id).ToListAsync(ct);
            var locks = await EditionWorkGuard.PageTranslationLocksAsync(_db, ctx.Chapter, pageIds, ct);
            try
            {
                foreach (var pageId in pageIds.Where(id => locks[id] is null))
                {
                    var page = await _pages.GetAsync(pageId, ct);
                    if (page is not null && page.BranchTranslationLayer(ctx.Language, cmd.UserId) > 0)
                        await _pages.SaveAsync(page, ct);
                }
            }
            catch (ConcurrentPageUpdateException ex)
            {
                return Fail(ex.Message, ResultErrorCodes.Conflict);
            }
        }

        ctx.Edition.Open(cmd.AssigneeUserId, baseSnapshotId, cmd.UserId, cmd.DueDate?.ToUniversalTime());
        _db.Notifications.Add(EditionWorkGuard.AssignedNotification(ctx, cmd.AssigneeUserId));
        await _db.SaveChangesAsync(ct);

        var assigneeName = await _db.Users.AsNoTracking().Where(u => u.Id == cmd.AssigneeUserId)
            .Select(u => u.FullName).FirstOrDefaultAsync(ct);
        return Result<ChapterEditionDto>.Success(ChapterEditionMapping.ToDto(
            ctx.Edition, assigneeName: assigneeName, originalLanguage: ctx.Chapter.Series.OriginalLanguage));
    }
}

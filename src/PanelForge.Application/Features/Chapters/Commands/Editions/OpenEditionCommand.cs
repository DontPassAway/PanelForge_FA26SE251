using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>
/// BR-34: Producer mở ấn bản dịch cho chương đã duyệt khóa. Ấn bản rẽ nhánh từ snapshot bản gốc: không mở lại giai đoạn
/// sản xuất nào, không tạo việc trên lưới; mỗi trang được chép bóng chữ gốc sang lớp bản dịch làm điểm bắt đầu.
/// </summary>
public sealed record OpenEditionCommand(Guid ChapterId, string LanguageCode, Guid AssigneeUserId, Guid UserId)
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

        var loaded = await EditionWorkGuard.LoadAsync(_db, cmd.ChapterId, cmd.LanguageCode, ct);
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

        var canOpen = await EditionWorkGuard.ValidateCanOpenEditionAsync(_db, ctx.Chapter, ct);
        if (!canOpen.IsSuccess) return Fail(canOpen.ErrorMessage!, canOpen.ErrorCode);

        // Bản gốc mà ấn bản rẽ nhánh: snapshot của ấn bản gốc (tạo khi Producer duyệt khóa chương)
        var original = ctx.Chapter.Series.OriginalLanguage;
        var baseSnapshotId = await _db.ChapterEditions.AsNoTracking()
            .Where(e => e.ChapterId == ctx.Chapter.Id && e.LanguageCode == original)
            .Select(e => e.CurrentSnapshotId).FirstOrDefaultAsync(ct);

        // Rẽ nhánh lớp bóng từng trang (Marten). Lớp đã có thì bỏ qua, nên lần lưu EF sau lỗi thì mở lại vẫn an toàn.
        var pageIds = await _db.Pages.AsNoTracking().Where(p => p.ChapterId == ctx.Chapter.Id)
            .OrderBy(p => p.PageNumber).Select(p => p.Id).ToListAsync(ct);
        try
        {
            foreach (var pageId in pageIds)
            {
                var page = await _pages.GetAsync(pageId, ct);
                if (page is null || page.BranchTranslationLayer(ctx.Language, cmd.UserId) == 0) continue;
                await _pages.SaveAsync(page, ct);
            }
        }
        catch (ConcurrentPageUpdateException ex)
        {
            return Fail(ex.Message, ResultErrorCodes.Conflict);
        }

        ctx.Edition.Open(cmd.AssigneeUserId, baseSnapshotId, cmd.UserId);
        _db.Notifications.Add(EditionWorkGuard.AssignedNotification(ctx, cmd.AssigneeUserId));
        await _db.SaveChangesAsync(ct);

        var assigneeName = await _db.Users.AsNoTracking().Where(u => u.Id == cmd.AssigneeUserId)
            .Select(u => u.FullName).FirstOrDefaultAsync(ct);
        return Result<ChapterEditionDto>.Success(ChapterEditionMapping.ToDto(
            ctx.Edition, assigneeName: assigneeName, originalLanguage: ctx.Chapter.Series.OriginalLanguage));
    }
}

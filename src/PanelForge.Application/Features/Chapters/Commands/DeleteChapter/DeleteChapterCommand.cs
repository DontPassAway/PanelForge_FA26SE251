using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.DeleteChapter;

public sealed record DeleteChapterCommand(Guid ChapterId, Guid UserId) : IRequest<Result<bool>>;

public sealed class DeleteChapterCommandHandler : IRequestHandler<DeleteChapterCommand, Result<bool>>
{
    private readonly IPanelForgeDbContext _dbContext;

    public DeleteChapterCommandHandler(IPanelForgeDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<Result<bool>> Handle(DeleteChapterCommand command, CancellationToken cancellationToken)
    {
        var chapter = await _dbContext.Chapters
            .FirstOrDefaultAsync(c => c.Id == command.ChapterId, cancellationToken);

        if (chapter == null)
            return Result<bool>.Failure($"Chapter {command.ChapterId} không tồn tại.");
        if (ChapterEditGuard.ReadOnlyReason(chapter) is { } readOnly)
            return Result<bool>.Failure(readOnly, ResultErrorCodes.ChapterReadOnly);

        // X1: Writer chỉ xoá chương do mình tạo; Producer xoá mọi chương trống
        var isProducer = (await SeriesCapabilities.GetSeriesAndStudioProducerIdsAsync(_dbContext, chapter.SeriesId, cancellationToken))
            .Contains(command.UserId);
        if (!chapter.CanBeDeletedBy(command.UserId, isProducer))
            return Result<bool>.Failure("Chỉ xoá được chương do bạn tạo.", ResultErrorCodes.Forbidden);

        // REL-11 (D3): chỉ xoá chương PreProduction rỗng; chương đã có dữ liệu phải Lưu trữ để giữ lịch sử
        if (chapter.Status != ChapterStatus.PreProduction || await ChapterHasDataAsync(chapter.Id, cancellationToken))
            return Result<bool>.Failure(
                "Chương đã có dữ liệu hoặc đã vào sản xuất, không xoá được. Hãy lưu trữ chương.",
                ResultErrorCodes.Conflict);

        chapter.DeletedBy = command.UserId.ToString();

        // Xóa thông thường -> DbContext tự động ép thành Soft-delete
        _dbContext.Chapters.Remove(chapter);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return Result<bool>.Success(true);
    }

    private async Task<bool> ChapterHasDataAsync(Guid chapterId, CancellationToken ct) =>
        await _dbContext.Pages.AnyAsync(p => p.ChapterId == chapterId, ct)
        || await _dbContext.ScriptLines.AnyAsync(l => l.ChapterId == chapterId, ct)
        || await _dbContext.ScriptVersions.AnyAsync(v => v.ChapterId == chapterId, ct)
        || await _dbContext.StageTasks.AnyAsync(t => t.ChapterId == chapterId, ct);
}

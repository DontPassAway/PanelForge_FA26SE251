using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.ArchiveChapter;

/// <summary>REL-11 (D3): Producer lưu trữ chương đã có dữ liệu thay vì xoá; lịch sử, audit, provenance giữ nguyên.</summary>
public sealed record ArchiveChapterCommand(Guid ChapterId, Guid UserId) : IRequest<Result<bool>>;

public sealed class ArchiveChapterCommandHandler : IRequestHandler<ArchiveChapterCommand, Result<bool>>
{
    private readonly IPanelForgeDbContext _dbContext;

    public ArchiveChapterCommandHandler(IPanelForgeDbContext dbContext) => _dbContext = dbContext;

    public async Task<Result<bool>> Handle(ArchiveChapterCommand command, CancellationToken cancellationToken)
    {
        var chapter = await _dbContext.Chapters.FirstOrDefaultAsync(c => c.Id == command.ChapterId, cancellationToken);
        if (chapter == null)
            return Result<bool>.Failure($"Chapter {command.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);

        var hasPublishedEdition = await _dbContext.ChapterEditions
            .AnyAsync(e => e.ChapterId == chapter.Id && e.Status == EditionStatus.Published, cancellationToken);
        if (hasPublishedEdition || chapter.Status is ChapterStatus.HandedOffAndPublished or ChapterStatus.Archived)
            return Result<bool>.Failure(
                hasPublishedEdition || chapter.Status == ChapterStatus.HandedOffAndPublished
                    ? "Chương đã có ấn bản phát hành, không lưu trữ được."
                    : "Chương đã được lưu trữ.",
                ResultErrorCodes.Conflict);

        chapter.Archive(command.UserId, DateTime.UtcNow);
        chapter.UpdatedBy = command.UserId.ToString();
        await _dbContext.SaveChangesAsync(cancellationToken);
        return Result<bool>.Success(true);
    }
}

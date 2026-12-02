using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.RestoreChapter;

/// <summary>REL-11 (D3): khôi phục chương lưu trữ về trạng thái trước khi lưu trữ.</summary>
public sealed record RestoreChapterCommand(Guid ChapterId, Guid UserId) : IRequest<Result<bool>>;

public sealed class RestoreChapterCommandHandler : IRequestHandler<RestoreChapterCommand, Result<bool>>
{
    private readonly IPanelForgeDbContext _dbContext;

    public RestoreChapterCommandHandler(IPanelForgeDbContext dbContext) => _dbContext = dbContext;

    public async Task<Result<bool>> Handle(RestoreChapterCommand command, CancellationToken cancellationToken)
    {
        var chapter = await _dbContext.Chapters.FirstOrDefaultAsync(c => c.Id == command.ChapterId, cancellationToken);
        if (chapter == null)
            return Result<bool>.Failure($"Chapter {command.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);
        if (chapter.Status != ChapterStatus.Archived)
            return Result<bool>.Failure("Chương không ở trạng thái lưu trữ.", ResultErrorCodes.Conflict);

        chapter.RestoreFromArchive();
        chapter.UpdatedBy = command.UserId.ToString();
        await _dbContext.SaveChangesAsync(cancellationToken);
        return Result<bool>.Success(true);
    }
}

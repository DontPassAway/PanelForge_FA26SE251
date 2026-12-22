using PanelForge.Domain.Enums;
using MediatR;
using PanelForge.Application.Features.Chapters.Commands.SetChapterCover;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Common.Interfaces.Persistence;

namespace PanelForge.Application.Features.Chapters.Commands.UpdateChapter;

public sealed record UpdateChapterCommand(
    Guid ChapterId,
    Guid UserId,
    string? Title,
    DateOnly? TargetReleaseDate,
    bool IncrementVersion,
    string? Outline = null,
    long? ExpectedChapterVersion = null,
    decimal? ChapterNumber = null,
    int? TargetPageCount = null
) : IRequest<Result<UpdateChapterResultDto>>;

public sealed class UpdateChapterCommandHandler : IRequestHandler<UpdateChapterCommand, Result<UpdateChapterResultDto>>
{
    private readonly IPanelForgeDbContext _dbContext;

    public UpdateChapterCommandHandler(IPanelForgeDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<Result<UpdateChapterResultDto>> Handle(UpdateChapterCommand command, CancellationToken cancellationToken)
    {
        var chapter = await _dbContext.Chapters
            .Include(c => c.Pages)
            .FirstOrDefaultAsync(c => c.Id == command.ChapterId, cancellationToken);

        if (chapter == null)
            return Result<UpdateChapterResultDto>.Failure($"Chapter {command.ChapterId} không tồn tại.");

        if (ChapterEditGuard.ReadOnlyReason(chapter) is { } readOnly)
            return Result<UpdateChapterResultDto>.Failure(readOnly, ResultErrorCodes.ChapterReadOnly);

        // BR-11: client gửi version đã đọc thì phải khớp, không thì người khác vừa sửa → 409 thay vì đè
        if (command.ExpectedChapterVersion is { } expected && expected != chapter.VersionVector)
            return Result<UpdateChapterResultDto>.Failure(
                $"Chương vừa được người khác cập nhật (expected={expected}, actual={chapter.VersionVector}). Tải lại rồi thử lại.",
                ResultErrorCodes.Conflict);

        List<ThreadRefDto> threadsAtOldNumber = [];
        // SCR-43 (D9a): số chương (cho phép lẻ như 12.5) chỉ đổi được khi còn PreProduction
        if (command.ChapterNumber is { } number && number != chapter.ChapterNumber)
        {
            if (number <= 0 || number != Math.Round(number, 1))
                return Result<UpdateChapterResultDto>.Failure("Số chương phải lớn hơn 0 và tối đa 1 chữ số thập phân.");
            if (chapter.Status != ChapterStatus.PreProduction)
                return Result<UpdateChapterResultDto>.Failure("Chương đã vào sản xuất, không đổi được số chương.", ResultErrorCodes.Conflict);
            var taken = await _dbContext.Chapters.AnyAsync(
                c => c.SeriesId == chapter.SeriesId && c.Id != chapter.Id && c.ChapterNumber == number, cancellationToken);
            if (taken)
                return Result<UpdateChapterResultDto>.Failure($"Số chương {number} đã tồn tại trong bộ truyện.", ResultErrorCodes.Conflict);
            threadsAtOldNumber = await _dbContext.PlotThreads.AsNoTracking()
                .Where(t => t.SeriesId == chapter.SeriesId && t.PlannedPayoffChapter == chapter.ChapterNumber)
                .OrderBy(t => t.Title)
                .Select(t => new ThreadRefDto(t.Id, t.Title))
                .ToListAsync(cancellationToken);
            chapter.Renumber(number);
        }

        if (command.TargetPageCount is { } target)
        {
            try
            {
                chapter.SetTargetPageCount(target);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                return Result<UpdateChapterResultDto>.Failure(ex.Message, ResultErrorCodes.Validation);
            }
            catch (InvalidOperationException ex)
            {
                return Result<UpdateChapterResultDto>.Failure(ex.Message, ResultErrorCodes.Conflict);
            }
        }

        chapter.UpdateDetails(command.Title, command.TargetReleaseDate, command.Outline);
        chapter.UpdatedBy = command.UserId.ToString();

        if (command.IncrementVersion)
        {
            chapter.IncrementVersion();
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        return Result<UpdateChapterResultDto>.Success(new UpdateChapterResultDto(new ChapterDto(
            Id: chapter.Id,
            SeriesId: chapter.SeriesId,
            ChapterNumber: chapter.ChapterNumber,
            Title: chapter.Title,
            TargetReleaseDate: chapter.TargetReleaseDate,
            VersionVector: chapter.VersionVector,
            CreatedAt: chapter.CreatedAt,
            UpdatedAt: chapter.UpdatedAt,
            CreatedBy: chapter.CreatedBy,
            PagesCount: chapter.Pages.Count,
            Status: chapter.Status,
            PublishedAt: chapter.PublishedAt,
            Outline: chapter.Outline,
            IsScriptFrozen: chapter.IsScriptFrozen,
            ScriptFrozenAt: chapter.ScriptFrozenAt,
            ScriptFrozenById: chapter.ScriptFrozenById,
            CoverUrl: SetChapterCoverCommandHandler.CoverUrl(chapter.Id, chapter.CoverImageSha256),
            ScriptContentHash: chapter.ScriptContentHash,
            ScriptStatus: chapter.ScriptStatus,
            ScriptSubmittedAt: chapter.ScriptSubmittedAt,
            LastSubmittedVersionId: chapter.LastSubmittedVersionId,
            PreviousSubmittedVersionId: chapter.PreviousSubmittedVersionId,
            TargetPageCount: chapter.TargetPageCount
        ), threadsAtOldNumber));
    }
}

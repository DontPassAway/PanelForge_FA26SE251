using MediatR;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Story.Common;
using PanelForge.Application.Features.Story.Models;

namespace PanelForge.Application.Features.Story.Commands.UpdateChapterStoryTime;

/// <summary>T1: Writer đặt thứ tự trong truyện và nhãn thời gian của chương (ghi đè cả hai; null = bỏ).</summary>
public sealed record UpdateChapterStoryTimeCommand(
    Guid SeriesId, Guid ChapterId, Guid UserId, int? InStoryOrder, string? StoryTimeLabel, uint RowVersion)
    : IRequest<Result<StoryChapterDto>>;

public sealed class UpdateChapterStoryTimeCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<UpdateChapterStoryTimeCommand, Result<StoryChapterDto>>
{
    public async Task<Result<StoryChapterDto>> Handle(UpdateChapterStoryTimeCommand cmd, CancellationToken ct)
    {
        if (!await StoryAccess.CanEditContentAsync(auth, cmd.UserId, cmd.SeriesId, ct))
            return StoryAccess.Forbidden<StoryChapterDto>("Series Writer, Editor or Producer required.");

        var chapter = await StoryAccess.FindChapterAsync(db, cmd.SeriesId, cmd.ChapterId, ct);
        if (chapter is null) return Result<StoryChapterDto>.Failure("Không tìm thấy chương.", ResultErrorCodes.NotFound);
        if (chapter.RowVersion != cmd.RowVersion) return StoryAccess.Stale<StoryChapterDto>("Chương");
        if (StoryAccess.Apply<StoryChapterDto>(() => chapter.SetStoryTime(cmd.InStoryOrder, cmd.StoryTimeLabel)) is { } invalid)
            return invalid;

        await StoryHistory.RecordAsync(db, auth, cmd.SeriesId, cmd.UserId, chapter, ct);
        await db.SaveChangesAsync(ct);
        return Result<StoryChapterDto>.Success(await StoryAccess.ChapterDtoAsync(db, chapter, ct));
    }
}

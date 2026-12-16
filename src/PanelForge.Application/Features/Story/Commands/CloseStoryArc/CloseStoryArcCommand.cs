using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Story.Common;
using PanelForge.Application.Features.Story.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Story.Commands.CloseStoryArc;

/// <summary>A2, A5: Writer đóng arc khi mọi chương của arc đã Frozen. L13 (xử lý tuyến đến hạn) thêm cùng tuyến truyện.</summary>
public sealed record CloseStoryArcCommand(Guid SeriesId, Guid ArcId, Guid UserId, uint RowVersion) : IRequest<Result<StoryArcDto>>;

public sealed class CloseStoryArcCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<CloseStoryArcCommand, Result<StoryArcDto>>
{
    public async Task<Result<StoryArcDto>> Handle(CloseStoryArcCommand cmd, CancellationToken ct)
    {
        if (!await StoryAccess.CanWriteAsync(auth, cmd.UserId, cmd.SeriesId, ct))
            return StoryAccess.Forbidden<StoryArcDto>("Chỉ Writer của Series được đóng arc.");

        var arc = await StoryAccess.FindArcAsync(db, cmd.SeriesId, cmd.ArcId, ct);
        if (arc is null) return Result<StoryArcDto>.Failure("Không tìm thấy arc.", ResultErrorCodes.NotFound);
        if (arc.RowVersion != cmd.RowVersion) return StoryAccess.Stale<StoryArcDto>("Arc");

        var chapters = await db.Chapters.AsNoTracking()
            .Where(c => c.Status != ChapterStatus.Archived
                        && db.StoryArcChapters.Any(l => l.StoryArcId == arc.Id && l.ChapterId == c.Id))
            .OrderBy(c => c.ChapterNumber)
            .ToListAsync(ct);
        if (StoryAccess.Apply<StoryArcDto>(() => arc.Close(chapters)) is { } blocked) return blocked;

        await db.SaveChangesAsync(ct);
        return Result<StoryArcDto>.Success(StoryArcDto.From(arc, chapters.Select(c => c.Id).ToList()));
    }
}

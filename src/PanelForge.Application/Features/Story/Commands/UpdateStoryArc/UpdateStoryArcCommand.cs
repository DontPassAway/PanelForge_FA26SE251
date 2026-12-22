using MediatR;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Story.Common;
using PanelForge.Application.Features.Story.Models;

namespace PanelForge.Application.Features.Story.Commands.UpdateStoryArc;

/// <summary>Writer đổi tên và mục tiêu arc (ghi đè cả hai).</summary>
public sealed record UpdateStoryArcCommand(Guid SeriesId, Guid ArcId, Guid UserId, string Title, string? Goal, uint RowVersion)
    : IRequest<Result<StoryArcDto>>;

public sealed class UpdateStoryArcCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<UpdateStoryArcCommand, Result<StoryArcDto>>
{
    public async Task<Result<StoryArcDto>> Handle(UpdateStoryArcCommand cmd, CancellationToken ct)
    {
        if (!await StoryAccess.CanEditContentAsync(auth, cmd.UserId, cmd.SeriesId, ct))
            return StoryAccess.Forbidden<StoryArcDto>("Series Writer, Editor or Producer required.");

        var arc = await StoryAccess.FindArcAsync(db, cmd.SeriesId, cmd.ArcId, ct);
        if (arc is null) return Result<StoryArcDto>.Failure("Không tìm thấy arc.", ResultErrorCodes.NotFound);
        if (arc.RowVersion != cmd.RowVersion) return StoryAccess.Stale<StoryArcDto>("Arc");
        if (StoryAccess.Apply<StoryArcDto>(() => arc.UpdateDetails(cmd.Title, cmd.Goal)) is { } invalid) return invalid;

        await StoryHistory.RecordAsync(db, auth, cmd.SeriesId, cmd.UserId, arc, ct);
        await db.SaveChangesAsync(ct);
        return Result<StoryArcDto>.Success(await StoryAccess.ArcDtoAsync(db, arc, ct));
    }
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Story.Common;
using PanelForge.Application.Features.Story.Models;
using PanelForge.Domain.Entities.Story;

namespace PanelForge.Application.Features.Story.Commands.CreateStoryArc;

/// <summary>Writer tạo arc (Planned), xếp cuối danh sách.</summary>
public sealed record CreateStoryArcCommand(Guid SeriesId, Guid UserId, string Title, string? Goal) : IRequest<Result<StoryArcDto>>;

public sealed class CreateStoryArcCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<CreateStoryArcCommand, Result<StoryArcDto>>
{
    public async Task<Result<StoryArcDto>> Handle(CreateStoryArcCommand cmd, CancellationToken ct)
    {
        if (!await StoryAccess.IsSeriesWriterAsync(auth, cmd.UserId, cmd.SeriesId, ct))
            return StoryAccess.Forbidden<StoryArcDto>("Chỉ Writer của Series được tạo arc.");

        var lastOrder = await db.StoryArcs.Where(a => a.SeriesId == cmd.SeriesId).MaxAsync(a => (int?)a.Order, ct) ?? 0;
        StoryArc arc = null!;
        if (StoryAccess.Apply<StoryArcDto>(() => arc = StoryArc.Create(cmd.SeriesId, cmd.Title, cmd.Goal, lastOrder + 1)) is { } invalid)
            return invalid;

        db.StoryArcs.Add(arc);
        await StoryHistory.RecordAsync(db, auth, cmd.SeriesId, cmd.UserId, arc, ct);
        await db.SaveChangesAsync(ct);
        return Result<StoryArcDto>.Success(StoryArcDto.From(arc, []));
    }
}

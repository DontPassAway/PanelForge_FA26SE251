using MediatR;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Story.Common;
using PanelForge.Application.Features.Story.Models;

namespace PanelForge.Application.Features.Story.Commands.ReopenStoryArc;

/// <summary>A3, A5: Writer mở lại arc đã đóng, lý do bắt buộc (≤ 500 ký tự).</summary>
public sealed record ReopenStoryArcCommand(Guid SeriesId, Guid ArcId, Guid UserId, string Reason, uint RowVersion)
    : IRequest<Result<StoryArcDto>>;

public sealed class ReopenStoryArcCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<ReopenStoryArcCommand, Result<StoryArcDto>>
{
    public async Task<Result<StoryArcDto>> Handle(ReopenStoryArcCommand cmd, CancellationToken ct)
    {
        if (!await StoryAccess.IsSeriesWriterAsync(auth, cmd.UserId, cmd.SeriesId, ct))
            return StoryAccess.Forbidden<StoryArcDto>("Chỉ Writer của Series được mở lại arc.");

        var arc = await StoryAccess.FindArcAsync(db, cmd.SeriesId, cmd.ArcId, ct);
        if (arc is null) return Result<StoryArcDto>.Failure("Không tìm thấy arc.", ResultErrorCodes.NotFound);
        if (arc.RowVersion != cmd.RowVersion) return StoryAccess.Stale<StoryArcDto>("Arc");
        if (StoryAccess.Apply<StoryArcDto>(() => arc.Reopen(cmd.Reason)) is { } invalid) return invalid;

        await StoryHistory.RecordAsync(db, auth, cmd.SeriesId, cmd.UserId, arc, ct, reason: cmd.Reason);
        await db.SaveChangesAsync(ct);
        return Result<StoryArcDto>.Success(await StoryAccess.ArcDtoAsync(db, arc, ct));
    }
}

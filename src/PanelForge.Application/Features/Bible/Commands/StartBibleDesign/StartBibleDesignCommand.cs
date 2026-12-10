using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Bible.Commands.StartBibleDesign;

public sealed record StartBibleDesignCommand(Guid SeriesId, Guid EntryId, Guid RevisionId, Guid ArtistId)
    : IRequest<Result<bool>>;

public sealed class StartBibleDesignCommandHandler(IPanelForgeDbContext db)
    : IRequestHandler<StartBibleDesignCommand, Result<bool>>
{
    public async Task<Result<bool>> Handle(StartBibleDesignCommand cmd, CancellationToken ct)
    {
        var isArtist = await db.SeriesMembers.AnyAsync(m => m.SeriesId == cmd.SeriesId
            && m.UserId == cmd.ArtistId && m.Role == WorkspaceRole.Artist && !m.IsDeleted, ct);
        if (!isArtist)
            return Result<bool>.Failure("Chỉ Artist của Series có thể bắt đầu thiết kế.", ResultErrorCodes.Forbidden);

        var entry = await db.BibleEntries
            .Where(e => e.Id == cmd.EntryId && db.SeriesBibles.Any(b => b.Id == e.SeriesBibleId && b.SeriesId == cmd.SeriesId))
            .Include(e => e.Revisions)
            .ThenInclude(r => r.Events.Where(ev => ev.Type == BibleRevisionEventType.DesignStarted))
            .FirstOrDefaultAsync(ct);
        var revision = entry?.LatestRevisionPerStage().FirstOrDefault(r => r.Id == cmd.RevisionId);
        if (entry is null || revision is null)
            return Result<bool>.Failure("Không tìm thấy thời kỳ hiện hành.", ResultErrorCodes.NotFound);

        if (entry.AssignedArtistFor(revision) != cmd.ArtistId)
            return Result<bool>.Failure("Việc thiết kế này được giao cho Artist khác.", ResultErrorCodes.Forbidden);

        if (entry.IsStub || entry.IsCrowd || !entry.IsVisualDesign || revision.IsLocked ||
            revision.ReviewStatus is not (BibleRevisionStatus.Draft or BibleRevisionStatus.ReworkRequired))
            return Result<bool>.Failure("Thời kỳ này không còn chờ vẽ.", ResultErrorCodes.Conflict);

        revision.StartDesign(cmd.ArtistId, revision.AssignedArtistUserId.HasValue ? revision.AssignedAt : entry.AssignedAt);
        await db.SaveChangesAsync(ct);
        return Result<bool>.Success(true);
    }
}

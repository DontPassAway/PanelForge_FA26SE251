using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Story.Common;
using PanelForge.Application.Features.Story.Models;

namespace PanelForge.Application.Features.Story.Commands.ReorderStoryArcs;

/// <summary>Writer sắp lại arc. Client gửi đủ mọi arc của Series theo thứ tự mới; thiếu, thừa hoặc token cũ → 409.</summary>
public sealed record ReorderStoryArcsCommand(Guid SeriesId, Guid UserId, IReadOnlyList<StoryArcOrderItem> Arcs)
    : IRequest<Result<IReadOnlyList<StoryArcDto>>>;

public sealed class ReorderStoryArcsCommandHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<ReorderStoryArcsCommand, Result<IReadOnlyList<StoryArcDto>>>
{
    public async Task<Result<IReadOnlyList<StoryArcDto>>> Handle(ReorderStoryArcsCommand cmd, CancellationToken ct)
    {
        if (!await StoryAccess.CanEditContentAsync(auth, cmd.UserId, cmd.SeriesId, ct))
            return StoryAccess.Forbidden<IReadOnlyList<StoryArcDto>>("Series Writer, Editor or Producer required.");

        var arcs = await db.StoryArcs.Where(a => a.SeriesId == cmd.SeriesId).ToDictionaryAsync(a => a.Id, ct);
        var sent = cmd.Arcs.Select(a => a.ArcId).ToHashSet();
        if (sent.Count != cmd.Arcs.Count || !sent.SetEquals(arcs.Keys))
            return Result<IReadOnlyList<StoryArcDto>>.Failure(
                "Danh sách arc đã đổi (có arc mới hoặc vừa bị xoá). Tải lại rồi sắp lại.", ResultErrorCodes.StaleData);
        if (cmd.Arcs.Any(a => arcs[a.ArcId].RowVersion != a.RowVersion))
            return StoryAccess.Stale<IReadOnlyList<StoryArcDto>>("Arc");

        for (var i = 0; i < cmd.Arcs.Count; i++)
        {
            var arc = arcs[cmd.Arcs[i].ArcId];
            if (arc.Order != i + 1) arc.MoveTo(i + 1);
        }
        foreach (var arc in arcs.Values)
            await StoryHistory.RecordAsync(db, auth, cmd.SeriesId, cmd.UserId, arc, ct);
        await db.SaveChangesAsync(ct);

        var links = await db.StoryArcChapters.AsNoTracking()
            .Where(l => sent.Contains(l.StoryArcId))
            .Join(db.Chapters.Where(c => c.Status != Domain.Enums.ChapterStatus.Archived),
                l => l.ChapterId, c => c.Id, (l, c) => new { l.StoryArcId, c.Id, c.ChapterNumber })
            .OrderBy(x => x.ChapterNumber)
            .ToListAsync(ct);
        IReadOnlyList<StoryArcDto> result = cmd.Arcs
            .Select(a => StoryArcDto.From(arcs[a.ArcId], links.Where(l => l.StoryArcId == a.ArcId).Select(l => l.Id).ToList()))
            .ToList();
        return Result<IReadOnlyList<StoryArcDto>>.Success(result);
    }
}

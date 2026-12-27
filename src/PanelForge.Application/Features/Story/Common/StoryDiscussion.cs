using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Story.Common;

public record StoryHistoryQuery(Guid Series, Guid Actor, StoryTargetType TargetType, Guid TargetId) : IRequest<Result<List<StoryRevision>>>;
public record StoryCommentsQuery(Guid Series, Guid Actor, StoryTargetType TargetType, Guid TargetId) : IRequest<Result<List<StoryComment>>>;
public record AddStoryComment(Guid Series, Guid Actor, StoryTargetType TargetType, Guid TargetId, string Body, Guid? Parent) : IRequest<Result<StoryComment>>;
public record ResolveStoryComment(Guid Series, Guid Actor, Guid Id) : IRequest<Result<StoryComment>>;

public sealed class StoryDiscussionHandlers(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth) :
    IRequestHandler<StoryHistoryQuery, Result<List<StoryRevision>>>, IRequestHandler<StoryCommentsQuery, Result<List<StoryComment>>>,
    IRequestHandler<AddStoryComment, Result<StoryComment>>, IRequestHandler<ResolveStoryComment, Result<StoryComment>>
{
    public async Task<Result<List<StoryRevision>>> Handle(StoryHistoryQuery q, CancellationToken ct)
    {
        if (!await StoryAccess.CanReadAsync(auth, q.Actor, q.Series, ct)) return StoryAccess.Forbidden<List<StoryRevision>>("Series access required.");
        return Result<List<StoryRevision>>.Success(await db.StoryRevisions.AsNoTracking()
            .Where(r => r.SeriesId == q.Series && r.TargetType == q.TargetType && r.TargetId == q.TargetId)
            .OrderByDescending(r => r.ChangedAt).ThenByDescending(r => r.Id).ToListAsync(ct));
    }

    public async Task<Result<List<StoryComment>>> Handle(StoryCommentsQuery q, CancellationToken ct)
    {
        if (!await StoryAccess.CanReadAsync(auth, q.Actor, q.Series, ct)) return StoryAccess.Forbidden<List<StoryComment>>("Series access required.");
        return Result<List<StoryComment>>.Success(await db.StoryComments.AsNoTracking()
            .Where(r => r.SeriesId == q.Series && r.TargetType == q.TargetType && r.TargetId == q.TargetId)
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(ct));
    }

    // SWS-D12: người đã hết việc vẫn góp ý được
    private Task<bool> CanComment(Guid actor, Guid series, CancellationToken ct) =>
        auth.HasSeriesReadRoleAsync(actor, series, [WorkspaceRole.Writer, WorkspaceRole.Editor, WorkspaceRole.Producer, WorkspaceRole.Artist, WorkspaceRole.Letterer], ct);

    public async Task<Result<StoryComment>> Handle(AddStoryComment c, CancellationToken ct)
    {
        if (!await CanComment(c.Actor, c.Series, ct)) return StoryAccess.Forbidden<StoryComment>("Comment access required.");
        var type = c.TargetType;
        var id = c.TargetId;
        if (c.Parent.HasValue)
        {
            var parent = await db.StoryComments.SingleOrDefaultAsync(x => x.Id == c.Parent && x.SeriesId == c.Series, ct);
            if (parent == null) return Result<StoryComment>.Failure("Comment not found.", ResultErrorCodes.NotFound);
            if (parent.ParentCommentId.HasValue) return Result<StoryComment>.Failure("Only one reply level is allowed.", ResultErrorCodes.Validation);
            type = parent.TargetType;
            id = parent.TargetId;
        }
        var exists = type switch
        {
            StoryTargetType.Arc => await db.StoryArcs.AnyAsync(a => a.SeriesId == c.Series && a.Id == id, ct),
            StoryTargetType.Thread => await db.PlotThreads.AnyAsync(a => a.SeriesId == c.Series && a.Id == id, ct),
            StoryTargetType.Fact => await db.StoryFacts.AnyAsync(a => a.SeriesId == c.Series && a.Id == id, ct),
            StoryTargetType.Chapter => await StoryAccess.FindChapterAsync(db, c.Series, id, ct) != null,
            StoryTargetType.Summary => await StoryAccess.FindChapterAsync(db, c.Series, id, ct) != null &&
                await db.ChapterSummaries.AnyAsync(s => s.ChapterId == id, ct),
            _ => false
        };
        if (!exists) return Result<StoryComment>.Failure("Story target not found.", ResultErrorCodes.NotFound);
        StoryComment comment;
        try { comment = new(c.Series, type, id, c.Parent, c.Body, c.Actor); }
        catch (ArgumentException ex) { return Result<StoryComment>.Failure(ex.Message, ResultErrorCodes.Validation); }
        db.StoryComments.Add(comment);
        if (c.Parent == null) await StoryHistory.NotifyAsync(db, c.Series, c.Actor, type, id, NotificationType.StoryCommentAdded,
            comment.Body[..Math.Min(100, comment.Body.Length)], ct);
        await db.SaveChangesAsync(ct);
        return Result<StoryComment>.Success(comment);
    }

    public async Task<Result<StoryComment>> Handle(ResolveStoryComment c, CancellationToken ct)
    {
        if (!await CanComment(c.Actor, c.Series, ct)) return StoryAccess.Forbidden<StoryComment>("Comment access required.");
        var comment = await db.StoryComments.SingleOrDefaultAsync(x => x.SeriesId == c.Series && x.Id == c.Id, ct);
        if (comment == null) return Result<StoryComment>.Failure("Comment not found.", ResultErrorCodes.NotFound);
        if (comment.AuthorId != c.Actor && !await StoryAccess.IsSeriesWriterAsync(auth, c.Actor, c.Series, ct))
            return StoryAccess.Forbidden<StoryComment>("Only the author or Writer can resolve this comment.");
        comment.Resolve(c.Actor);
        await db.SaveChangesAsync(ct);
        return Result<StoryComment>.Success(comment);
    }
}

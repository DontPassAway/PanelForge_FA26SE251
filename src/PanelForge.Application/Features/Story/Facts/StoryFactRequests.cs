using System.ComponentModel.DataAnnotations;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Story.Common;
using PanelForge.Domain.Entities.Story;

namespace PanelForge.Application.Features.Story.Facts;

public record FactInput(Guid SubjectEntryId, string Predicate, Guid? ObjectEntryId, string? Value,
    [property: System.Text.Json.Serialization.JsonRequired] decimal FromChapter, decimal? ToChapter);
public sealed record UpdateFactInput(Guid SubjectEntryId, string Predicate, Guid? ObjectEntryId, string? Value,
    decimal FromChapter, decimal? ToChapter, [Required] uint? RowVersion)
    : FactInput(SubjectEntryId, Predicate, ObjectEntryId, Value, FromChapter, ToChapter);
public sealed record EndFactInput([property: System.Text.Json.Serialization.JsonRequired] decimal ToChapter, [Required] uint? RowVersion);
public sealed record GetFactsQuery(Guid SeriesId, Guid UserId, Guid? SubjectEntryId, decimal? AtChapter)
    : IRequest<Result<List<StoryFact>>>;
public sealed record CreateFactCommand(Guid SeriesId, Guid UserId, FactInput Body) : IRequest<Result<StoryFact>>;
public sealed record UpdateFactCommand(Guid SeriesId, Guid UserId, Guid Id, UpdateFactInput Body) : IRequest<Result<StoryFact>>;
public sealed record EndFactCommand(Guid SeriesId, Guid UserId, Guid Id, EndFactInput Body) : IRequest<Result<StoryFact>>;
public sealed record DeleteFactCommand(Guid SeriesId, Guid UserId, Guid Id, uint RowVersion) : IRequest<Result<StoryFact>>;

public sealed class StoryFactHandlers(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth) :
    IRequestHandler<GetFactsQuery, Result<List<StoryFact>>>,
    IRequestHandler<CreateFactCommand, Result<StoryFact>>, IRequestHandler<UpdateFactCommand, Result<StoryFact>>,
    IRequestHandler<EndFactCommand, Result<StoryFact>>, IRequestHandler<DeleteFactCommand, Result<StoryFact>>
{
    public async Task<Result<List<StoryFact>>> Handle(GetFactsQuery q, CancellationToken ct)
    {
        if (!await StoryAccess.CanReadAsync(auth, q.UserId, q.SeriesId, ct))
            return StoryAccess.Forbidden<List<StoryFact>>("Series read access required.");
        var query = db.StoryFacts.AsNoTracking().Where(f => f.SeriesId == q.SeriesId);
        if (q.SubjectEntryId is Guid subject) query = query.Where(f => f.SubjectEntryId == subject);
        if (q.AtChapter is decimal at)
            query = query.Where(f => f.FromChapter <= at && (f.ToChapter == null || at < f.ToChapter));
        return Result<List<StoryFact>>.Success(await query.OrderBy(f => f.FromChapter).ThenBy(f => f.Id).ToListAsync(ct));
    }

    public Task<Result<StoryFact>> Handle(CreateFactCommand c, CancellationToken ct) =>
        Write(c.SeriesId, c.UserId, null, null, c.Body, null, ct);
    public Task<Result<StoryFact>> Handle(UpdateFactCommand c, CancellationToken ct) =>
        Write(c.SeriesId, c.UserId, c.Id, c.Body.RowVersion, c.Body, null, ct);
    public Task<Result<StoryFact>> Handle(EndFactCommand c, CancellationToken ct) =>
        Write(c.SeriesId, c.UserId, c.Id, c.Body.RowVersion, null, c.Body.ToChapter, ct);
    public Task<Result<StoryFact>> Handle(DeleteFactCommand c, CancellationToken ct) =>
        Write(c.SeriesId, c.UserId, c.Id, c.RowVersion, null, null, ct);

    private async Task<Result<StoryFact>> Write(Guid series, Guid user, Guid? id, uint? version,
        FactInput? body, decimal? end, CancellationToken ct)
    {
        if (!await StoryAccess.CanWriteAsync(auth, user, series, ct))
            return StoryAccess.Forbidden<StoryFact>("Series Writer required.");
        StoryFact? fact = null;
        if (id.HasValue)
        {
            fact = await db.StoryFacts.SingleOrDefaultAsync(f => f.SeriesId == series && f.Id == id, ct);
            if (fact == null) return Result<StoryFact>.Failure("Fact not found.", ResultErrorCodes.NotFound);
            if (!version.HasValue) return Result<StoryFact>.Failure("rowVersion required.", ResultErrorCodes.Validation);
            if (fact.RowVersion != version) return StoryAccess.Stale<StoryFact>("Fact");
        }
        if (body != null)
        {
            var ids = new HashSet<Guid> { body.SubjectEntryId };
            if (body.ObjectEntryId is Guid target) ids.Add(target);
            if (await db.BibleEntries.CountAsync(e => e.SeriesBible.SeriesId == series && ids.Contains(e.Id), ct) != ids.Count)
                return Result<StoryFact>.Failure("Entries must belong to the series.", ResultErrorCodes.Validation);
        }
        try
        {
            if (fact == null)
            {
                fact = new StoryFact(series, body!.SubjectEntryId, body.Predicate, body.ObjectEntryId,
                    body.Value, body.FromChapter, body.ToChapter, "Manual", user);
                db.StoryFacts.Add(fact);
            }
            else if (body != null)
                fact.Update(body.SubjectEntryId, body.Predicate, body.ObjectEntryId, body.Value, body.FromChapter, body.ToChapter, user);
            else if (end.HasValue)
                fact.Update(fact.SubjectEntryId, fact.Predicate, fact.ObjectEntryId, fact.Value, fact.FromChapter, end, user);
            else db.StoryFacts.Remove(fact);
            await db.SaveChangesAsync(ct);
            return Result<StoryFact>.Success(fact);
        }
        catch (ArgumentException ex) { return Result<StoryFact>.Failure(ex.Message, ResultErrorCodes.Validation); }
        catch (DbUpdateConcurrencyException) { return StoryAccess.Stale<StoryFact>("Fact"); }
    }
}

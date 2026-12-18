using System.ComponentModel.DataAnnotations;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Story.Common;
using PanelForge.Application.Features.Story.Models;
using PanelForge.Domain.Entities.Story;

namespace PanelForge.Application.Features.Story.Facts;

public record FactInput(Guid SubjectEntryId, string Predicate, Guid? ObjectEntryId, string? Value,
    [property: System.Text.Json.Serialization.JsonRequired] decimal FromChapter, decimal? ToChapter);
public sealed record UpdateFactInput(Guid SubjectEntryId, string Predicate, Guid? ObjectEntryId, string? Value,
    decimal FromChapter, decimal? ToChapter, [Required] uint? RowVersion)
    : FactInput(SubjectEntryId, Predicate, ObjectEntryId, Value, FromChapter, ToChapter);
public sealed record EndFactInput([property: System.Text.Json.Serialization.JsonRequired] decimal ToChapter, [Required] uint? RowVersion);
public sealed record GetFactsQuery(Guid SeriesId, Guid UserId, Guid? SubjectEntryId, decimal? AtChapter)
    : IRequest<Result<List<StoryFactDto>>>;
public sealed record CreateFactCommand(Guid SeriesId, Guid UserId, FactInput Body) : IRequest<Result<StoryFactDto>>;
public sealed record UpdateFactCommand(Guid SeriesId, Guid UserId, Guid Id, UpdateFactInput Body) : IRequest<Result<StoryFactDto>>;
public sealed record EndFactCommand(Guid SeriesId, Guid UserId, Guid Id, EndFactInput Body) : IRequest<Result<StoryFactDto>>;
public sealed record DeleteFactCommand(Guid SeriesId, Guid UserId, Guid Id, uint RowVersion) : IRequest<Result<StoryFactDto>>;

public sealed class StoryFactHandlers(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth) :
    IRequestHandler<GetFactsQuery, Result<List<StoryFactDto>>>,
    IRequestHandler<CreateFactCommand, Result<StoryFactDto>>, IRequestHandler<UpdateFactCommand, Result<StoryFactDto>>,
    IRequestHandler<EndFactCommand, Result<StoryFactDto>>, IRequestHandler<DeleteFactCommand, Result<StoryFactDto>>
{
    public async Task<Result<List<StoryFactDto>>> Handle(GetFactsQuery q, CancellationToken ct)
    {
        if (!await StoryAccess.CanReadAsync(auth, q.UserId, q.SeriesId, ct))
            return StoryAccess.Forbidden<List<StoryFactDto>>("Series read access required.");
        var query = db.StoryFacts.AsNoTracking().Where(f => f.SeriesId == q.SeriesId);
        if (q.SubjectEntryId is Guid subject) query = query.Where(f => f.SubjectEntryId == subject);
        if (q.AtChapter is decimal at)
            query = query.Where(f => f.FromChapter <= at && (f.ToChapter == null || at < f.ToChapter));
        var facts = await query.OrderBy(f => f.FromChapter).ThenBy(f => f.Id)
            .Select(f => StoryFactDto.From(f)).ToListAsync(ct);
        return Result<List<StoryFactDto>>.Success(facts);
    }

    public Task<Result<StoryFactDto>> Handle(CreateFactCommand c, CancellationToken ct) =>
        Write(c.SeriesId, c.UserId, null, null, c.Body, null, ct);
    public Task<Result<StoryFactDto>> Handle(UpdateFactCommand c, CancellationToken ct) =>
        Write(c.SeriesId, c.UserId, c.Id, c.Body.RowVersion, c.Body, null, ct);
    public Task<Result<StoryFactDto>> Handle(EndFactCommand c, CancellationToken ct) =>
        Write(c.SeriesId, c.UserId, c.Id, c.Body.RowVersion, null, c.Body.ToChapter, ct);
    public Task<Result<StoryFactDto>> Handle(DeleteFactCommand c, CancellationToken ct) =>
        Write(c.SeriesId, c.UserId, c.Id, c.RowVersion, null, null, ct);

    private async Task<Result<StoryFactDto>> Write(Guid series, Guid user, Guid? id, uint? version,
        FactInput? body, decimal? end, CancellationToken ct)
    {
        if (!await StoryAccess.CanEditContentAsync(auth, user, series, ct))
            return StoryAccess.Forbidden<StoryFactDto>("Series Writer, Editor or Producer required.");
        StoryFact? fact = null;
        if (id.HasValue)
        {
            fact = await db.StoryFacts.SingleOrDefaultAsync(f => f.SeriesId == series && f.Id == id, ct);
            if (fact == null) return Result<StoryFactDto>.Failure("Fact not found.", ResultErrorCodes.NotFound);
            if (!version.HasValue) return Result<StoryFactDto>.Failure("rowVersion required.", ResultErrorCodes.Validation);
            if (fact.RowVersion != version) return StoryAccess.Stale<StoryFactDto>("Fact");
        }
        if (body != null)
        {
            var ids = new HashSet<Guid> { body.SubjectEntryId };
            if (body.ObjectEntryId is Guid target) ids.Add(target);
            if (await db.BibleEntries.CountAsync(e => e.SeriesBible.SeriesId == series && ids.Contains(e.Id), ct) != ids.Count)
                return Result<StoryFactDto>.Failure("Entries must belong to the series.", ResultErrorCodes.Validation);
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
            await StoryHistory.RecordAsync(db, auth, series, user, fact, ct, deleted: body == null && end == null);
            await db.SaveChangesAsync(ct);
            return Result<StoryFactDto>.Success(StoryFactDto.From(fact));
        }
        catch (ArgumentException ex) { return Result<StoryFactDto>.Failure(ex.Message, ResultErrorCodes.Validation); }
        catch (DbUpdateConcurrencyException) { return StoryAccess.Stale<StoryFactDto>("Fact"); }
    }
}

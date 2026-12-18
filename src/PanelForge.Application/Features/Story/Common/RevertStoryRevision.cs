using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Story.Common;

public record RevertStoryRevision(Guid Series, Guid Actor, Guid RevisionId, uint RowVersion) : IRequest<Result<StoryRevision>>;

public sealed class RevertStoryRevisionHandler(IPanelForgeDbContext db, IWorkspaceAuthorizationService auth)
    : IRequestHandler<RevertStoryRevision, Result<StoryRevision>>
{
    private static Result<StoryRevision> Stale() => StoryAccess.Stale<StoryRevision>("Story target");

    public async Task<Result<StoryRevision>> Handle(RevertStoryRevision c, CancellationToken ct)
    {
        if (!await StoryAccess.IsSeriesWriterAsync(auth, c.Actor, c.Series, ct))
            return StoryAccess.Forbidden<StoryRevision>("Series Writer required.");
        var revision = await db.StoryRevisions.SingleOrDefaultAsync(r => r.Id == c.RevisionId && r.SeriesId == c.Series, ct);
        if (revision == null) return Result<StoryRevision>.Failure("Revision not found.", ResultErrorCodes.NotFound);
        var id = revision.TargetId;
        var history = db.StoryRevisions.Where(r => r.SeriesId == c.Series && r.TargetType == revision.TargetType && r.TargetId == id);
        var previous = await history.Where(r => r.ChangedAt < revision.ChangedAt).OrderByDescending(r => r.ChangedAt)
            .ThenByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        var current = JsonSerializer.Deserialize<JsonElement>(revision.SnapshotJson);
        bool deleted = revision.TargetType == StoryTargetType.Fact && current.GetProperty("deleted").GetBoolean();
        if (previous == null && !deleted) return Result<StoryRevision>.Failure("No previous snapshot.", ResultErrorCodes.Conflict);
        var state = deleted ? current : JsonSerializer.Deserialize<JsonElement>(previous!.SnapshotJson);
        T Read<T>(string name) => state.GetProperty(name).Deserialize<T>()!;
        object target;
        List<Guid>? links = null;
        bool removeFact = false;
        try
        {
            switch (revision.TargetType)
            {
                case StoryTargetType.Thread:
                    var thread = await PlotThreadStore.FindAsync(db, c.Series, id, ct);
                    if (thread == null || thread.RowVersion != c.RowVersion) return Stale();
                    thread.UpdateDetails(Read<string>("Title"), Read<PlotThreadKind>("Kind"));
                    thread.MovePlannedPayoff(Read<decimal?>("PlannedPayoffChapter"), await PlotThreadStore.PositionsAsync(db, [thread], ct));
                    thread.UpdatedAt = DateTime.UtcNow;
                    target = thread;
                    break;
                case StoryTargetType.Arc:
                    var arc = await StoryAccess.FindArcAsync(db, c.Series, id, ct);
                    if (arc == null || arc.RowVersion != c.RowVersion) return Stale();
                    var status = Read<StoryArcStatus>("Status");
                    if (arc.Status != status)
                    {
                        if (status == StoryArcStatus.Closed)
                        {
                            var chapters = await db.Chapters.Where(ch => ch.SeriesId == c.Series && ch.Status != ChapterStatus.Archived &&
                                db.StoryArcChapters.Any(l => l.ChapterId == ch.Id && l.StoryArcId == id)).ToListAsync(ct);
                            var numbers = chapters.Select(ch => ch.ChapterNumber).ToHashSet();
                            var threads = await db.PlotThreads.Include(t => t.Beats).Where(t => t.SeriesId == c.Series).ToListAsync(ct);
                            if (threads.Any(t => t.IsDueIn(numbers))) return Result<StoryRevision>.Failure("Resolve due threads first.", ResultErrorCodes.Conflict);
                            arc.Close(chapters);
                        }
                        else if (arc.Status == StoryArcStatus.Closed) arc.Reopen($"Revert {revision.Id}");
                        if (arc.Status != status) throw new InvalidOperationException("Arc status transition unavailable.");
                    }
                    arc.UpdateDetails(Read<string>("Title"), Read<string?>("Goal"));
                    var order = Read<int>("Order");
                    if (order != arc.Order)
                    {
                        var others = await db.StoryArcs.Where(a => a.SeriesId == c.Series && a.Id != id)
                            .OrderBy(a => a.Order).ToListAsync(ct);
                        others.Insert(Math.Clamp(order - 1, 0, others.Count), arc);
                        for (int i = 0; i < others.Count; i++)
                        {
                            var moved = others[i];
                            if (moved.Order == i + 1) continue;
                            moved.MoveTo(i + 1);
                            if (moved.Id != id) await StoryHistory.RecordAsync(db, auth, c.Series, c.Actor, moved, ct, reason: "Restore arc order");
                        }
                    }
                    arc.UpdatedAt = DateTime.UtcNow;
                    target = arc;
                    break;
                case StoryTargetType.Chapter:
                    var chapter = await StoryAccess.FindChapterAsync(db, c.Series, id, ct);
                    if (chapter == null || chapter.RowVersion != c.RowVersion) return Stale();
                    links = Read<List<Guid>>("ArcIds");
                    var existing = await db.StoryArcChapters.Where(l => l.ChapterId == id).ToListAsync(ct);
                    foreach (var link in existing.Where(l => !links.Contains(l.StoryArcId)))
                    {
                        (await StoryAccess.FindArcAsync(db, c.Series, link.StoryArcId, ct))?.EnsureChaptersEditable();
                        db.StoryArcChapters.Remove(link);
                    }
                    foreach (var arcId in links.Except(existing.Select(l => l.StoryArcId)))
                    {
                        var linked = await StoryAccess.FindArcAsync(db, c.Series, arcId, ct) ?? throw new InvalidOperationException("Arc unavailable.");
                        db.StoryArcChapters.Add(linked.Link(chapter));
                    }
                    chapter.SetStoryTime(Read<int?>("InStoryOrder"), Read<string?>("StoryTimeLabel"));
                    chapter.UpdatedAt = DateTime.UtcNow;
                    target = chapter;
                    break;
                case StoryTargetType.Summary:
                    var parent = await StoryAccess.FindChapterAsync(db, c.Series, id, ct);
                    var summary = await db.ChapterSummaries.SingleOrDefaultAsync(s => s.ChapterId == id, ct);
                    if (parent == null || summary == null || summary.RowVersion != c.RowVersion) return Stale();
                    var version = Read<Guid>("ScriptVersionId");
                    if (parent.ScriptStatus != ScriptStatus.Frozen || parent.FrozenScriptVersionId != version)
                        throw new InvalidOperationException("Summary belongs to a different script version.");
                    summary.Update(version, Read<string>("Text"), Read<ChapterSummarySource>("Source"), Read<Guid?>("SourceSuggestionId"), c.Actor);
                    target = summary;
                    break;
                case StoryTargetType.Fact:
                    var fact = await db.StoryFacts.SingleOrDefaultAsync(f => f.SeriesId == c.Series && f.Id == id, ct);
                    var subject = Read<Guid>("SubjectEntryId");
                    var referenceIds = new HashSet<Guid> { subject };
                    if (Read<Guid?>("ObjectEntryId") is Guid entryId) referenceIds.Add(entryId);
                    if (await db.BibleEntries.CountAsync(e => e.SeriesBible.SeriesId == c.Series && referenceIds.Contains(e.Id), ct) != referenceIds.Count)
                        throw new InvalidOperationException("The fact references an unavailable entry.");
                    if (deleted)
                    {
                        if (fact != null || Read<uint>("RowVersion") != c.RowVersion || await history.AnyAsync(r => r.ChangedAt > revision.ChangedAt, ct)) return Stale();
                        fact = StoryFact.Restore(id, c.Series, Read<Guid>("SubjectEntryId"), Read<string>("Predicate"), Read<Guid?>("ObjectEntryId"),
                            Read<string?>("Value"), Read<decimal>("FromChapter"), Read<decimal?>("ToChapter"), Read<string>("Source"), Read<Guid>("CreatedBy"), c.Actor);
                        db.StoryFacts.Add(fact);
                    }
                    else
                    {
                        if (fact == null || fact.RowVersion != c.RowVersion) return Stale();
                        removeFact = Read<bool>("deleted");
                        if (removeFact) db.StoryFacts.Remove(fact);
                        else fact.Update(Read<Guid>("SubjectEntryId"), Read<string>("Predicate"), Read<Guid?>("ObjectEntryId"),
                            Read<string?>("Value"), Read<decimal>("FromChapter"), Read<decimal?>("ToChapter"), c.Actor);
                    }
                    target = fact;
                    break;
                default:
                    return Result<StoryRevision>.Failure("Unknown target.", ResultErrorCodes.Validation);
            }
            var result = await StoryHistory.RecordAsync(db, auth, c.Series, c.Actor, target, ct, removeFact, links, revert: revision.Id);
            await db.SaveChangesAsync(ct);
            return Result<StoryRevision>.Success(result);
        }
        catch (ArgumentException ex) { return Result<StoryRevision>.Failure(ex.Message, ResultErrorCodes.Validation); }
        catch (InvalidOperationException ex) { return Result<StoryRevision>.Failure(ex.Message, ResultErrorCodes.Conflict); }
        catch (DbUpdateConcurrencyException) { return Stale(); }
        catch (DbUpdateException) when (deleted)
        {
            if (await db.StoryFacts.AsNoTracking().AnyAsync(f => f.Id == id && f.SeriesId == c.Series, ct)) return Stale();
            throw;
        }
    }
}

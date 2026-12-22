using MediatR;
using PanelForge.Application.Features.Story.Common;
using PanelForge.Domain.Common;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Consistency.Common;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Story.Facts;

public sealed record BackfillStoryFactsCommand(Guid UserId) : IRequest<BackfillFactsResult>;
public sealed record BackfillFactsResult(int Added, int Existing, int UnresolvedCharacters, int InvalidMarkers);

public sealed class BackfillStoryFactsHandler(IPanelForgeDbContext db)
    : IRequestHandler<BackfillStoryFactsCommand, BackfillFactsResult>
{
    public async Task<BackfillFactsResult> Handle(BackfillStoryFactsCommand cmd, CancellationToken ct)
    {
        var entries = await db.BibleEntries.AsNoTracking().Select(e => new
        {
            e.Id, e.Name, e.Category, e.SeriesBible.SeriesId, e.DetailsJson
        }).ToListAsync(ct);
        var characters = entries.Where(e => e.Category == BibleEntryCategory.Character).ToList();
        var byId = characters.ToDictionary(e => (e.SeriesId, e.Id));
        var byName = characters.ToLookup(e => (e.SeriesId, BibleNameNormalizer.Normalize(e.Name)));
        var existing = await db.StoryFacts.AsNoTracking().Where(f => f.Source == "Migrated")
            .Select(f => new { f.SubjectEntryId, f.Predicate, f.ObjectEntryId, f.Value, f.FromChapter }).ToListAsync(ct);
        var keys = existing.Select(f => (f.SubjectEntryId, f.Predicate, f.ObjectEntryId, f.Value, f.FromChapter)).ToHashSet();
        var candidates = new List<StoryFact>();
        int added = 0, duplicates = 0, unresolved = 0, invalid = 0;
        foreach (var entry in entries)
        {
            CheckEntry data;
            try { data = new CheckEntry(entry.Id, entry.Name, entry.Category, null, detailsJson: entry.DetailsJson); }
            catch (InvalidOperationException) { invalid++; continue; }
            if (data.DiesAtChapter is int death) Add(entry.Id, "Status", null, "Dead", death, data.RevivesAtChapter);
            if (data.RevivesAtChapter is int revival) Add(entry.Id, "Status", null, "Alive", revival, null);
            if (data.AvailableFromChapter is int available && entry.Category == BibleEntryCategory.Prop)
                Add(entry.Id, "Status", null, "Available", available, null);
            foreach (var known in data.KnownBy ?? [])
            {
                var person = known.CharacterId is Guid id
                    ? byId.GetValueOrDefault((entry.SeriesId, id))
                    : null;
                person ??= byName[(entry.SeriesId, BibleNameNormalizer.Normalize(known.Character))].Take(2).ToArray() switch
                    {
                        [var match] => match,
                        _ => null
                    };
                if (person == null) unresolved++;
                else Add(person.Id, "Knows", entry.Id, null, known.FromChapter, null);
            }

            void Add(Guid subject, string predicate, Guid? target, string? value, decimal from, decimal? to)
            {
                StoryFact fact;
                try { fact = new StoryFact(entry.SeriesId, subject, predicate, target, value, from, to, "Migrated", cmd.UserId); }
                catch (ArgumentException) { invalid++; return; }
                if (!keys.Add((subject, predicate, target, value, from))) { duplicates++; return; }
                db.StoryFacts.Add(fact);
                candidates.Add(fact);
                added++;
            }
        }
        var revisions = candidates.ToDictionary(f => f.Id, f => StoryHistory.RecordImportedFact(db, f));
        // Concurrent maintenance runs may have collected the same markers. Retry only
        // when a competing transaction committed at least one of our pending keys.
        while (added > 0)
        {
            try { await db.SaveChangesAsync(ct); break; }
            catch (DbUpdateException)
            {
                var committed = await db.StoryFacts.AsNoTracking().Where(f => f.Source == "Migrated")
                    .Select(f => new { f.SubjectEntryId, f.Predicate, f.ObjectEntryId, f.Value, f.FromChapter }).ToListAsync(ct);
                var committedKeys = committed.Select(f => (f.SubjectEntryId, f.Predicate, f.ObjectEntryId, f.Value, f.FromChapter)).ToHashSet();
                var collisions = candidates.Where(f => committedKeys.Contains((f.SubjectEntryId, f.Predicate, f.ObjectEntryId, f.Value, f.FromChapter))).ToList();
                if (collisions.Count == 0) throw;
                db.StoryRevisions.RemoveRange(collisions.Select(f => revisions[f.Id]));
                db.StoryFacts.RemoveRange(collisions);
                candidates.RemoveAll(collisions.Contains);
                added -= collisions.Count;
                duplicates += collisions.Count;
            }
        }
        return new(added, duplicates, unresolved, invalid);
    }
}

using PanelForge.Application.Features.Story.Common;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Story.Facts;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Story;

public class StoryFactTests
{
    private readonly PanelForgeDbContext db = InMemoryDb.Create();
    private readonly Guid writer = Guid.NewGuid();
    private readonly Guid reader = Guid.NewGuid();
    private readonly Series series;
    private readonly SeriesBible bible;
    private readonly BibleEntry hero;
    private StoryFactHandlers Handler => new(db, new WorkspaceAuthorizationService(db));

    public StoryFactTests()
    {
        var studio = StudioWorkspace.Create("Studio", Guid.NewGuid());
        series = Series.Create(studio.Id, "Series", ReadingDirection.RightToLeft);
        bible = SeriesBible.Create(series.Id, studio.Id, "Bible");
        hero = bible.AddEntry(BibleEntryCategory.Character, "H", "Hero", "Lead",
            """{"deathChapter":2,"revivesAtChapter":4}""");
        db.StudioWorkspaces.Add(studio);
        db.Series.Add(series);
        db.SeriesBibles.Add(bible);
        db.WorkspaceMembers.AddRange(WorkspaceMember.Create(studio.Id, writer, WorkspaceRole.Member),
            WorkspaceMember.Create(studio.Id, reader, WorkspaceRole.Member));
        db.SeriesWorkSlots.Add(TestSlot.Of(series.Id, writer, WorkspaceRole.Writer));
        db.SaveChanges();
    }

    [Fact]
    public async Task RevertingDeletedFactRestoresIdAndValue()
    {
        var fact = (await Handler.Handle(new CreateFactCommand(series.Id, writer, new(hero.Id, "Status", null, "Dead", 1, null)), default)).Value!;
        Assert.True((await Handler.Handle(new DeleteFactCommand(series.Id, writer, fact.Id, fact.RowVersion), default)).IsSuccess);
        var deletion = db.StoryRevisions.OrderByDescending(r => r.ChangedAt).First();
        var revert = new RevertStoryRevisionHandler(db, new WorkspaceAuthorizationService(db));
        Assert.True((await revert.Handle(new(series.Id, writer, deletion.Id, fact.RowVersion), default)).IsSuccess);
        Assert.Equal(fact.Id, db.StoryFacts.Single().Id);
        Assert.Equal("Dead", db.StoryFacts.Single().Value);
    }

    [Theory]
    [InlineData("At", null, 3)]
    [InlineData("Knows", null, 3)]
    [InlineData("Has", null, 3)]
    [InlineData("RelatesTo", null, 3)]
    [InlineData("Status", "Lost", 3)]
    [InlineData("Status", "Missing", 2)]
    public void InvalidFactsAreRejected(string predicate, string? value, int end) =>
        Assert.Throws<ArgumentException>(() => new StoryFact(series.Id, hero.Id, predicate, null, value, 2, end, "Manual", writer));

    [Theory]
    [InlineData(WorkspaceRole.Letterer)]
    [InlineData(WorkspaceRole.Artist)]
    public async Task WriterControlsFactsAndReadersSeeEffectiveInterval(WorkspaceRole role)
    {
        // Plan 41: Publisher không còn dòng ở Series (vai cấp Studio, Q44); quyền đọc của Publisher nằm ở StudioPublisherMembershipTests
        db.SeriesWorkSlots.Add(TestSlot.Of(series.Id, reader, role));
        await db.SaveChangesAsync();
        var body = new FactInput(hero.Id, "Status", null, "Dead", 1.5m, null);
        Assert.Equal(ResultErrorCodes.Forbidden, (await Handler.Handle(new CreateFactCommand(series.Id, reader, body), default)).ErrorCode);
        var fact = (await Handler.Handle(new CreateFactCommand(series.Id, writer, body), default)).Value!;
        var edit = new UpdateFactInput(hero.Id, "Status", null, "Injured", 1.5m, null, fact.RowVersion);
        Assert.Equal(ResultErrorCodes.Forbidden, (await Handler.Handle(new UpdateFactCommand(series.Id, reader, fact.Id, edit), default)).ErrorCode);
        Assert.Equal(ResultErrorCodes.Forbidden, (await Handler.Handle(new EndFactCommand(series.Id, reader, fact.Id, new(3, fact.RowVersion)), default)).ErrorCode);
        Assert.Equal(ResultErrorCodes.Forbidden, (await Handler.Handle(new DeleteFactCommand(series.Id, reader, fact.Id, fact.RowVersion), default)).ErrorCode);
        Assert.Equal("Injured", (await Handler.Handle(new UpdateFactCommand(series.Id, writer, fact.Id, edit), default)).Value!.Value);
        Assert.Equal(ResultErrorCodes.StaleData, (await Handler.Handle(new DeleteFactCommand(series.Id, writer, fact.Id, fact.RowVersion + 1), default)).ErrorCode);
        Assert.Single((await Handler.Handle(new GetFactsQuery(series.Id, reader, hero.Id, 99), default)).Value!);
        Assert.True((await Handler.Handle(new EndFactCommand(series.Id, writer, fact.Id, new(3, fact.RowVersion)), default)).IsSuccess);
        Assert.Empty((await Handler.Handle(new GetFactsQuery(series.Id, reader, hero.Id, 1.4m), default)).Value!);
        Assert.Single((await Handler.Handle(new GetFactsQuery(series.Id, reader, hero.Id, 1.5m), default)).Value!);
        Assert.Empty((await Handler.Handle(new GetFactsQuery(series.Id, reader, hero.Id, 3), default)).Value!);
        Assert.True((await Handler.Handle(new DeleteFactCommand(series.Id, writer, fact.Id, fact.RowVersion), default)).IsSuccess);
        Assert.Empty(db.StoryFacts);
        Assert.Equal(4, db.StoryRevisions.Count());
    }

    [Fact]
    public async Task BackfillMapsCurrentMarkersOnce()
    {
        var json = $$$"""{"notBeforeChapter":1,"revealedFromChapter":3,"KnownBy":[{"Character":"hero","FromChapter":4},{"characterId":"{{{hero.Id}}}","fromChapter":5},{"character":"Absent","fromChapter":2}]}""";
        var prop = bible.AddEntry(BibleEntryCategory.Prop, "P", "Key", "Key", json);
        db.BibleEntries.Add(prop);
        await db.SaveChangesAsync();
        var backfill = new BackfillStoryFactsHandler(db);
        Assert.Equal(new BackfillFactsResult(5, 0, 1, 0), await backfill.Handle(new(writer), default));
        Assert.Equal(new BackfillFactsResult(0, 5, 1, 0), await backfill.Handle(new(writer), default));
        var facts = await db.StoryFacts.ToListAsync();
        Assert.All(facts, f => Assert.Equal("Migrated", f.Source));
        Assert.Contains(facts, f => f.SubjectEntryId == hero.Id && f.Value == "Dead" && f.FromChapter == 2 && f.ToChapter == 4);
        Assert.Contains(facts, f => f.SubjectEntryId == hero.Id && f.Value == "Alive" && f.FromChapter == 4 && f.ToChapter == null);
        Assert.Contains(facts, f => f.SubjectEntryId == prop.Id && f.Value == "Available" && f.FromChapter == 1);
        foreach (int chapter in new[] { 4, 5 })
            Assert.Contains(facts, f => f.Predicate == "Knows" && f.SubjectEntryId == hero.Id && f.ObjectEntryId == prop.Id && f.FromChapter == chapter);
        Assert.Equal(json, (await db.BibleEntries.AsNoTracking().SingleAsync(e => e.Id == prop.Id)).DetailsJson);
    }
}

using PanelForge.Application.Features.Story.Common;
using FluentAssertions;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Story.Commands.AssignChapterToArcs;
using PanelForge.Application.Features.Story.Commands.CloseStoryArc;
using PanelForge.Application.Features.Story.Commands.CreateStoryArc;
using PanelForge.Application.Features.Story.Commands.PlotThreads;
using PanelForge.Application.Features.Story.Models;
using PanelForge.Application.Features.Story.Queries.GetPlotThreads;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Story;

/// <summary>Spec V3 §3, §7.5, §7.8: quyền tuyến (chỉ Writer), token, dòng đã xoá, L13 khi đóng arc.</summary>
public class PlotThreadHandlerTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _writerId = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly Series _series;
    private readonly Chapter _ch1;
    private readonly Chapter _ch2;
    private readonly Chapter _ch5;
    private readonly ScriptLine _line;
    private readonly BibleEntry _entry;

    public PlotThreadHandlerTests()
    {
        var workspace = StudioWorkspace.Create("Studio", Guid.NewGuid());
        _series = Series.Create(workspace.Id, "S", ReadingDirection.RightToLeft);
        _db.StudioWorkspaces.Add(workspace);
        _db.Series.Add(_series);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(workspace.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(workspace.Id, _writerId, WorkspaceRole.Member),
            WorkspaceMember.Create(workspace.Id, _editorId, WorkspaceRole.Member));
        _db.SeriesMembers.AddRange(
            SeriesMember.Create(_series.Id, _writerId, WorkspaceRole.Writer),
            SeriesMember.Create(_series.Id, _editorId, WorkspaceRole.Editor));
        _ch1 = Chapter.Create(_series.Id, 1);
        _ch2 = Chapter.Create(_series.Id, 2);
        _ch5 = Chapter.Create(_series.Id, 5);
        _db.Chapters.AddRange(_ch1, _ch2, _ch5);
        _line = ScriptLine.Create(_ch1.Id, 1, text: "Cô ấy giấu chiếc chìa khoá dưới gối.");
        _db.ScriptLines.Add(_line);
        var bible = SeriesBible.Create(_series.Id, workspace.Id, "Bible");
        _entry = bible.AddEntry(BibleEntryCategory.Character, "CHR-01", "Lan", "Nhân vật chính");
        _db.SeriesBibles.Add(bible);
        _db.BibleEntries.Add(_entry);
        _db.SaveChanges();
    }

    private PlotThreadCommandHandlers Handlers => new(_db, new WorkspaceAuthorizationService(_db));

    private async Task<PlotThreadDto> CreateThread(decimal? planned = null, string title = "Chìa khoá") =>
        (await Handlers.Handle(new CreatePlotThreadCommand(_series.Id, _writerId, title, PlotThreadKind.Mystery,
            new BeatAnchorInput(_ch1.Id, _line.Id, "chiếc chìa khoá"), planned), default)).Value!.Thread;

    [Fact]
    public async Task ThreadUndoRestoresContentAndPreservesPayoffBeatAndStatus()
    {
        var original = await CreateThread(planned: 2m);
        await Handlers.Handle(new UpdatePlotThreadCommand(_series.Id, original.Id, _editorId, "Edited",
            PlotThreadKind.Promise, original.RowVersion), default);
        var edit = _db.StoryRevisions.Single(r => r.ChangedBy == _editorId);
        var closed = (await Handlers.Handle(new AddThreadBeatCommand(_series.Id, original.Id, _writerId,
            PlotBeatKind.Payoff, new(_ch2.Id), original.RowVersion), default)).Value!.Thread;
        var handler = new RevertStoryRevisionHandler(_db, new WorkspaceAuthorizationService(_db));
        (await handler.Handle(new(_series.Id, _writerId, edit.Id, closed.RowVersion), default)).IsSuccess.Should().BeTrue();
        var thread = _db.PlotThreads.Single();
        thread.Title.Should().Be(original.Title);
        thread.Kind.Should().Be(original.Kind);
        thread.Status.Should().Be(PlotThreadStatus.Resolved);
        thread.Beats.Count.Should().Be(2);
        (await Handlers.Handle(new RetractThreadBeatCommand(_series.Id, thread.Id, thread.ResolvedByBeatId!.Value,
            _editorId, "Undo", thread.RowVersion), default)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task Create_AnchorsSetupToSavedLine_AndGetListsIt()
    {
        var thread = await CreateThread();
        await Handlers.Handle(new SetPlotThreadEntryCommand(_series.Id, thread.Id, _entry.Id, _writerId, true), default);

        var list = (await new GetPlotThreadsQueryHandler(_db, new WorkspaceAuthorizationService(_db))
            .Handle(new GetPlotThreadsQuery(_series.Id, _editorId), default)).Value!;
        var dto = list.Should().ContainSingle().Subject;
        dto.Beats.Should().ContainSingle(b => b.BeatKind == PlotBeatKind.Setup && b.ScriptLineId == _line.Id
                                              && b.QuotedText == "chiếc chìa khoá" && !b.IsLineDeleted && !b.IsRetracted);
        dto.Entries.Should().ContainSingle(e => e.BibleEntryId == _entry.Id && e.Name == "Lan");
    }

    [Fact]
    public async Task DeletedLine_KeepsQuote_AndIsFlagged()
    {
        var thread = await CreateThread();
        _db.ScriptLines.Remove(_line);
        await _db.SaveChangesAsync();

        var beat = (await new GetPlotThreadsQueryHandler(_db, new WorkspaceAuthorizationService(_db))
            .Handle(new GetPlotThreadsQuery(_series.Id, _writerId), default)).Value!.Single().Beats.Single();
        (beat.IsLineDeleted, beat.QuotedText).Should().Be((true, "chiếc chìa khoá"));

        (await Handlers.Handle(new AddThreadBeatCommand(_series.Id, thread.Id, _writerId, PlotBeatKind.Hint,
            new BeatAnchorInput(_ch1.Id, _line.Id), thread.RowVersion), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Theory]
    [InlineData("producer")]
    [InlineData("editor")]
    public async Task ThreadEditorsCanEditContentButOnlyWriterChangesStatus(string who)
    {
        var userId = who == "producer" ? _producerId : _editorId;
        var thread = await CreateThread();
        var h = Handlers;

        (await h.Handle(new CreatePlotThreadCommand(_series.Id, userId, "X", PlotThreadKind.Promise, new(_ch1.Id), null), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await h.Handle(new UpdatePlotThreadCommand(_series.Id, thread.Id, userId, "X", PlotThreadKind.Promise, thread.RowVersion), default))
            .IsSuccess.Should().BeTrue();
        (await h.Handle(new AddThreadBeatCommand(_series.Id, thread.Id, userId, PlotBeatKind.Hint, new(_ch2.Id), thread.RowVersion), default))
            .IsSuccess.Should().BeTrue();
        (await h.Handle(new AddThreadBeatCommand(_series.Id, thread.Id, userId, PlotBeatKind.Payoff, new(_ch2.Id), thread.RowVersion), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await h.Handle(new RetractThreadBeatCommand(_series.Id, thread.Id, thread.Beats[0].Id, userId, "x", thread.RowVersion), default))
            .IsSuccess.Should().BeTrue();
        (await h.Handle(new AbandonPlotThreadCommand(_series.Id, thread.Id, userId, "x", thread.RowVersion), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await h.Handle(new ReopenPlotThreadCommand(_series.Id, thread.Id, userId, "x", thread.RowVersion), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await h.Handle(new MovePlannedPayoffCommand(_series.Id, thread.Id, userId, 5m, thread.RowVersion), default))
            .IsSuccess.Should().BeTrue();
        (await h.Handle(new SetPlotThreadEntryCommand(_series.Id, thread.Id, _entry.Id, userId, true), default))
            .IsSuccess.Should().BeTrue();
        _db.StoryRevisions.Count(r => r.TargetId == thread.Id).Should().Be(6);
    }

    [Fact]
    public async Task StaleThreadToken_Returns409()
    {
        var thread = await CreateThread();
        (await Handlers.Handle(new AddThreadBeatCommand(_series.Id, thread.Id, _writerId, PlotBeatKind.Hint,
            new(_ch2.Id), thread.RowVersion + 1), default))
            .ErrorCode.Should().Be(ResultErrorCodes.StaleData);
        (await Handlers.Handle(new MovePlannedPayoffCommand(_series.Id, thread.Id, _writerId, 5m, thread.RowVersion + 1), default))
            .ErrorCode.Should().Be(ResultErrorCodes.StaleData);
    }

    [Fact]
    public async Task AddPayoff_ReturnsWarnings_AndResolves()
    {
        var thread = await CreateThread();
        await Handlers.Handle(new AddThreadBeatCommand(_series.Id, thread.Id, _writerId, PlotBeatKind.RedHerring, new(_ch5.Id), thread.RowVersion), default);
        var result = await Handlers.Handle(new AddThreadBeatCommand(_series.Id, thread.Id, _writerId, PlotBeatKind.Payoff, new(_ch2.Id), thread.RowVersion), default);

        result.Value!.Warnings.Select(w => w.Code).Should().Equal("L9");
        result.Value.Thread.Status.Should().Be(PlotThreadStatus.Resolved);
    }

    // ---- L13 khi đóng arc ----

    private async Task<StoryArcDto> FrozenArcWith(params Chapter[] chapters)
    {
        var auth = new WorkspaceAuthorizationService(_db);
        var arc = (await new CreateStoryArcCommandHandler(_db, auth).Handle(
            new CreateStoryArcCommand(_series.Id, _writerId, "Arc 1", null), default)).Value!;
        foreach (var c in chapters)
        {
            await new AssignChapterToArcsCommandHandler(_db, auth).Handle(
                new AssignChapterToArcsCommand(_series.Id, c.Id, _writerId, [arc.Id], c.RowVersion), default);
            c.SubmitScript(_writerId);
            c.StartProduction(_producerId, "hash");
        }
        await _db.SaveChangesAsync();
        return arc;
    }

    private Task<Result<ClosedStoryArcDto>> Close(StoryArcDto arc, params ArcThreadResolution[] resolutions) =>
        new CloseStoryArcCommandHandler(_db, new WorkspaceAuthorizationService(_db)).Handle(
            new CloseStoryArcCommand(_series.Id, arc.Id, _writerId, arc.RowVersion, resolutions), default);

    [Fact]
    public async Task CloseArc_MissingResolution_Returns409WithDueList()
    {
        var due = await CreateThread(planned: 2m);
        await CreateThread(planned: 5m, title: "Ngoài arc");
        var arc = await FrozenArcWith(_ch1, _ch2);

        var result = await Close(arc);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        var list = result.ErrorDetails!.GetType().GetProperty("dueThreads")!.GetValue(result.ErrorDetails)
            as IEnumerable<DueThreadDto>;
        list!.Select(d => d.ThreadId).Should().Equal(due.Id);
        (await _db.StoryArcs.FindAsync(arc.Id))!.Status.Should().NotBe(StoryArcStatus.Closed);
    }

    [Fact]
    public async Task CloseArc_AttachPayoff_ResolvesThread()
    {
        var due = await CreateThread(planned: 2m);
        var arc = await FrozenArcWith(_ch1, _ch2);

        var result = await Close(arc, new ArcThreadResolution(due.Id, ArcThreadAction.AttachPayoff, Payoff: new(_ch2.Id)));

        result.Value!.Status.Should().Be(StoryArcStatus.Closed);
        (await _db.PlotThreads.FindAsync(due.Id))!.Status.Should().Be(PlotThreadStatus.Resolved);
        _db.StoryRevisions.Count(r => r.TargetId == due.Id).Should().Be(2);
    }

    [Fact]
    public async Task CloseArc_MovePayoff_MustLeaveArc()
    {
        var due = await CreateThread(planned: 2m);
        var arc = await FrozenArcWith(_ch1, _ch2);

        (await Close(arc, new ArcThreadResolution(due.Id, ArcThreadAction.MovePayoff, NewPlannedPayoffChapter: 1m)))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await Close(arc, new ArcThreadResolution(due.Id, ArcThreadAction.MovePayoff, NewPlannedPayoffChapter: 5m)))
            .Value!.Status.Should().Be(StoryArcStatus.Closed);
        (await _db.PlotThreads.FindAsync(due.Id))!.PlannedPayoffChapter.Should().Be(5m);
    }

    [Fact]
    public async Task CloseArc_Abandon_NeedsReason()
    {
        var due = await CreateThread(planned: 1m);
        var arc = await FrozenArcWith(_ch1);

        (await Close(arc, new ArcThreadResolution(due.Id, ArcThreadAction.Abandon)))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await Close(arc, new ArcThreadResolution(due.Id, ArcThreadAction.Abandon, Reason: "Cắt tuyến")))
            .Value!.Status.Should().Be(StoryArcStatus.Closed);
        (await _db.PlotThreads.FindAsync(due.Id))!.Status.Should().Be(PlotThreadStatus.Abandoned);
    }

    [Fact]
    public async Task CloseArc_ExtraResolution_Returns409()
    {
        var notDue = await CreateThread(planned: 5m);
        var arc = await FrozenArcWith(_ch1);

        (await Close(arc, new ArcThreadResolution(notDue.Id, ArcThreadAction.Abandon, Reason: "x")))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }
}

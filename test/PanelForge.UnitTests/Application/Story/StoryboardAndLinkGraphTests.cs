using FluentAssertions;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Chapters.Queries.GetChapterStoryboard;
using PanelForge.Application.Features.ScriptVersions;
using PanelForge.Application.Features.Story.Queries.GetSeriesLinkGraph;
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

/// <summary>MIG-10 (GY-1 bản đọc theo vai) và MIG-13 (bảng Liên kết, Publisher 403).</summary>
public class StoryboardAndLinkGraphTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _writerId = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly Guid _artistId = Guid.NewGuid();
    private readonly Guid _publisherId = Guid.NewGuid();
    private readonly Series _series;
    private readonly Chapter _chapter;
    private readonly Panel _panel1;
    private readonly Panel _panel2;
    private readonly ScriptLine _line1;
    private readonly ScriptLine _line2;
    private readonly BibleEntry _lan;
    private readonly BibleEntry _house;
    private readonly PlotThread _thread;

    public StoryboardAndLinkGraphTests()
    {
        var workspace = StudioWorkspace.Create("Studio", Guid.NewGuid());
        _series = Series.Create(workspace.Id, "S", ReadingDirection.RightToLeft);
        _db.StudioWorkspaces.Add(workspace);
        _db.Series.Add(_series);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(workspace.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(workspace.Id, _writerId, WorkspaceRole.Member),
            WorkspaceMember.Create(workspace.Id, _editorId, WorkspaceRole.Member),
            WorkspaceMember.Create(workspace.Id, _artistId, WorkspaceRole.Member),
            WorkspaceMember.Create(workspace.Id, _publisherId, WorkspaceRole.Publisher));
        _db.SeriesMembers.AddRange(
            SeriesMember.Create(_series.Id, _writerId, WorkspaceRole.Writer),
            SeriesMember.Create(_series.Id, _editorId, WorkspaceRole.Editor),
            SeriesMember.Create(_series.Id, _artistId, WorkspaceRole.Artist));

        _chapter = Chapter.Create(_series.Id, 1, "Mở đầu");
        var page = Page.CreateNew(_chapter.Id, 1, LayoutFormat.StandardPage, 1000, 1500, 300);
        _panel1 = Panel.Create(page.Id, 1, 1, direction: "Cận cảnh Lan");
        _panel2 = Panel.Create(page.Id, 2, 2);
        _line1 = ScriptLine.Create(_chapter.Id, 1, text: "Lan bước vào căn nhà cũ.");
        _line1.AssignToPanel(_panel1.Id);
        _line2 = ScriptLine.Create(_chapter.Id, 2, dialogueText: "Có ai không?", speakerLabel: "Lan",
            narrationMode: NarrationMode.Flashback);
        _line2.AssignToPanel(_panel2.Id);
        _db.Chapters.Add(_chapter);
        _db.Pages.Add(page);
        _db.Panels.AddRange(_panel1, _panel2);
        _db.ScriptLines.AddRange(_line1, _line2);

        var bible = SeriesBible.Create(_series.Id, workspace.Id, "Bible");
        _lan = bible.AddEntry(BibleEntryCategory.Character, "CHR-01", "Lan", "Nhân vật chính");
        _house = bible.AddEntry(BibleEntryCategory.Location, "LOC-01", "Căn nhà cũ", "Nhà");
        var locked = _lan.AddRevision("v1", "{}", "h", authorId: _writerId, stageName: "Mặc định", isInitialVersion: true);
        locked.SubmitConcept(Guid.NewGuid(), "https://r2.example/x.png", null);
        locked.Lock(_editorId);
        _db.SeriesBibles.Add(bible);
        _db.BibleEntries.AddRange(_lan, _house);
        _db.BibleEntryRevisions.Add(locked);
        _db.ScriptLineBibleLinks.AddRange(
            ScriptLineBibleLink.Create(_line1.Id, _lan.Id, "Lan"),
            ScriptLineBibleLink.Create(_line1.Id, _house.Id, "căn nhà cũ"),
            ScriptLineBibleLink.Create(_line2.Id, _lan.Id, "Lan"));

        _thread = PlotThread.Create(_series.Id, "Căn nhà", PlotThreadKind.Mystery, _writerId,
            new BeatAnchor(_chapter, _line2, "Có ai"), null);
        _db.PlotThreads.Add(_thread);
        _db.PlotThreadEntryLinks.Add(new PlotThreadEntryLink(_thread.Id, _house.Id));
        _db.SaveChanges();
    }

    private async Task SubmitCurrentScript()
    {
        var (rows, hash, count) = await ScriptSnapshotBuilder.BuildAsync(_db, _chapter.Id, default);
        var version = ScriptVersion.Create(_chapter.Id, 1, "v1", _writerId, hash, ScriptSnapshotBuilder.Serialize(rows), count);
        _db.ScriptVersions.Add(version);
        _chapter.SubmitScript(_writerId, version.Id);
        await _db.SaveChangesAsync();
    }

    private async Task AddLiveLine()
    {
        var extra = ScriptLine.Create(_chapter.Id, 3, text: "Cửa đóng sập.");
        extra.AssignToPanel(_panel2.Id);
        _db.ScriptLines.Add(extra);
        await _db.SaveChangesAsync();
    }

    private Task<Result<ChapterStoryboardDto>> Storyboard(Guid userId) =>
        new GetChapterStoryboardQueryHandler(_db, new WorkspaceAuthorizationService(_db))
            .Handle(new GetChapterStoryboardQuery(_chapter.Id, userId), default);

    private static int LineCount(ChapterStoryboardDto s) => s.Pages.SelectMany(p => p.Panels).Sum(p => p.Lines.Count);

    [Fact]
    public async Task NeverSubmitted_NonWriterGets409_WriterReadsLive()
    {
        (await Storyboard(_editorId)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await Storyboard(_artistId)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        var live = (await Storyboard(_writerId)).Value!;
        live.Chapter.VersionShown.Should().BeNull();
        LineCount(live).Should().Be(2);
    }

    [Fact]
    public async Task WriterSeesLive_EditorSeesLastSubmittedVersion()
    {
        await SubmitCurrentScript();
        await AddLiveLine();

        LineCount((await Storyboard(_writerId)).Value!).Should().Be(3);
        var editor = (await Storyboard(_editorId)).Value!;
        editor.Chapter.VersionShown!.Number.Should().Be(1);
        LineCount(editor).Should().Be(2);
    }

    [Fact]
    public async Task Frozen_EveryoneReadsFrozenVersion()
    {
        await SubmitCurrentScript();
        _chapter.StartProduction(_producerId, "hash");
        await _db.SaveChangesAsync();
        await AddLiveLine();

        foreach (var user in new[] { _writerId, _editorId, _artistId })
        {
            var s = (await Storyboard(user)).Value!;
            s.Chapter.VersionShown!.Number.Should().Be(1);
            LineCount(s).Should().Be(2);
        }
    }

    [Fact]
    public async Task Panels_AggregateBibleEntries_AndCarryBeats()
    {
        await SubmitCurrentScript();
        var s = (await Storyboard(_editorId)).Value!;

        var panels = s.Pages.Single().Panels;
        panels.Select(p => (p.PanelId, p.ReadingOrder)).Should().Equal((_panel1.Id, 1), (_panel2.Id, 2));
        panels[0].Direction.Should().Be("Cận cảnh Lan");

        var p1Entries = panels[0].BibleEntries;
        p1Entries.Select(e => e.Name).Should().BeEquivalentTo("Lan", "Căn nhà cũ");
        p1Entries.Single(e => e.Id == _lan.Id).CanonStatus.Should().Be(BibleRevisionStatus.CanonLocked);
        p1Entries.Single(e => e.Id == _lan.Id).LineIds.Should().Equal(_line1.Id);
        p1Entries.Single(e => e.Id == _house.Id).CanonStatus.Should().Be(BibleRevisionStatus.Draft);

        var line2 = panels[1].Lines.Single();
        (line2.CharacterName, line2.NarrationMode, line2.Type).Should().Be(("Lan", NarrationMode.Flashback, "Dialogue"));
        line2.BibleLinks.Should().ContainSingle(l => l.BibleEntryId == _lan.Id && l.SurfaceText == "Lan");

        panels[0].Beats.Should().BeEmpty();
        panels[1].Beats.Should().ContainSingle(b => b.ThreadId == _thread.Id && b.BeatKind == PlotBeatKind.Setup
                                                    && b.ScriptLineId == _line2.Id && b.QuotedText == "Có ai");
        s.ChapterBeats.Should().BeEmpty();
        s.Threads.Should().ContainSingle(t => t.Id == _thread.Id && t.Status == PlotThreadStatus.Open);
    }

    [Fact]
    public async Task SubmittedView_SkipsBeatsOnLinesNotInVersion()
    {
        await SubmitCurrentScript();
        await AddLiveLine();
        var extra = _db.ScriptLines.Single(l => l.LineOrder == 3);
        var hint = PlotThread.Create(_series.Id, "Cửa", PlotThreadKind.Subplot, _writerId, new BeatAnchor(_chapter, extra), null);
        _db.PlotThreads.Add(hint);
        await _db.SaveChangesAsync();

        var editor = (await Storyboard(_editorId)).Value!;
        editor.Pages.SelectMany(p => p.Panels).SelectMany(p => p.Beats).Should().NotContain(b => b.ThreadId == hint.Id);
        editor.ChapterBeats.Should().BeEmpty();

        var writer = (await Storyboard(_writerId)).Value!;
        writer.Pages.Single().Panels[1].Beats.Should().Contain(b => b.ThreadId == hint.Id);
    }

    // ---- MIG-13 ----

    private Task<Result<SeriesLinkGraphDto>> Graph(Guid userId) =>
        new GetSeriesLinkGraphQueryHandler(_db, new WorkspaceAuthorizationService(_db))
            .Handle(new GetSeriesLinkGraphQuery(_series.Id, userId), default);

    [Fact]
    public async Task LinkGraph_PublisherForbidden_ProductionRolesAllowed()
    {
        (await Graph(_publisherId)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await Graph(Guid.NewGuid())).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        foreach (var user in new[] { _producerId, _writerId, _editorId, _artistId })
            (await Graph(user)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task LinkGraph_Shape_EntriesViaThreadLinkAndBindingOnly()
    {
        var arc = StoryArc.Create(_series.Id, "Arc 1", null, 1);
        _db.StoryArcs.Add(arc);
        _db.StoryArcChapters.Add(arc.Link(_chapter));
        _db.ChapterBibleBindings.Add(ChapterBibleBinding.Create(_chapter.Id, _lan.Id, null, ChapterBibleBindingSource.Highlight));
        _db.BibleEntries.Add(SeriesBible.Create(_series.Id, Guid.NewGuid(), "x").AddEntry(BibleEntryCategory.Prop, "PRP-01", "Không liên kết", "Đạo cụ"));
        await _db.SaveChangesAsync();

        var g = (await Graph(_writerId)).Value!;

        g.Arcs.Should().ContainSingle(a => a.Id == arc.Id && a.ChapterIds.SequenceEqual(new[] { _chapter.Id }));
        g.Chapters.Should().ContainSingle(c => c.Id == _chapter.Id && c.ArcIds.SequenceEqual(new[] { arc.Id }));
        var thread = g.Threads.Single();
        thread.Beats.Should().ContainSingle(b => b.BeatKind == PlotBeatKind.Setup && b.ChapterId == _chapter.Id);
        thread.BibleEntryIds.Should().Equal(_house.Id);

        g.BibleEntries.Select(e => e.Name).Should().BeEquivalentTo("Lan", "Căn nhà cũ");
        var lan = g.BibleEntries.Single(e => e.Id == _lan.Id);
        (lan.CanonStatus, lan.ChapterIds.Single(), lan.ThreadIds.Count).Should().Be((BibleRevisionStatus.CanonLocked, _chapter.Id, 0));
        g.BibleEntries.Single(e => e.Id == _house.Id).ThreadIds.Should().Equal(_thread.Id);
    }
}

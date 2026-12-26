using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Commands.CreateChapter;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Application.Features.Series.Commands.CreateSeries;
using PanelForge.Application.Features.SeriesCollaborations;
using PanelForge.Application.Features.Workspaces.Commands.CreatePersonalWorkspace;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.SeriesCollaborations;

/// <summary>Spec V3 §15.1 bước 6 và 8: Studio nhận đề nghị nhập bản sao (COL-03, COL-04, COL-12).</summary>
public class SeriesImportTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly User _writer = User.Create("writer@test.com", "Nguyễn Writer");
    private readonly User _producer = User.Create("producer@test.com", "Producer");
    private readonly StudioWorkspace _studio;
    private readonly PassThroughUnitOfWork _uow = new();
    private readonly Guid _seriesId;
    private readonly Guid _chapter1;
    private readonly Guid _chapter2;
    private readonly Guid _archived;
    private readonly Guid _entryId;
    private readonly Guid _lineId;
    private readonly Guid _panelId;

    public SeriesImportTests()
    {
        _studio = StudioWorkspace.Create("Koma Studio", _producer.Id);
        _db.Users.AddRange(_writer, _producer);
        _db.StudioWorkspaces.Add(_studio);
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_studio.Id, _producer.Id, WorkspaceRole.Producer));
        _db.SaveChanges();

        var ws = new CreatePersonalWorkspaceCommandHandler(_db).Handle(new CreatePersonalWorkspaceCommand(_writer.Id), default).Result;
        _seriesId = new CreateSeriesCommandHandler(_db)
            .Handle(new CreateSeriesCommand(ws.Value!.Id, _writer.Id, "Nguyên tác", Synopsis: "Giới thiệu"), default).Result.Value!.Id;
        _chapter1 = NewChapter(1);
        _chapter2 = NewChapter(2);
        _archived = NewChapter(3);
        _db.Chapters.Find(_archived)!.Archive(_writer.Id, DateTime.UtcNow);

        var bible = _db.SeriesBibles.Single(b => b.SeriesId == _seriesId);
        var entry = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "Lan", "Nữ chính");
        entry.AddRevision("Khởi tạo", "{}", "hash-lan", _writer.Id, isInitialVersion: true);
        _db.BibleEntries.Add(entry);
        _entryId = entry.Id;

        var page = Page.CreateNew(_chapter1, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
        _db.Pages.Add(page);
        var panel = Panel.Create(page.Id, 1, 1, "{}", "Toàn cảnh sân trường");
        _db.Panels.Add(panel);
        _panelId = panel.Id;
        var line = ScriptLine.Create(_chapter1, 1, kind: ScriptLineKind.Dialogue, speakerLabel: "Lan", text: "Chào cậu");
        line.AssignToPanel(panel.Id);
        _db.ScriptLines.Add(line);
        _lineId = line.Id;
        _db.ScriptLineBibleLinks.Add(ScriptLineBibleLink.Create(line.Id, entry.Id, "Lan"));

        var chapter1 = _db.Chapters.Find(_chapter1)!;
        var arc = StoryArc.Create(_seriesId, "Arc mở đầu", "Gặp gỡ", 1);
        _db.StoryArcs.Add(arc);
        _db.StoryArcChapters.Add(arc.Link(chapter1));
        var thread = PlotThread.Create(_seriesId, "Bí mật của Lan", PlotThreadKind.Mystery, _writer.Id,
            new BeatAnchor(chapter1, line), null);
        _db.PlotThreads.Add(thread);
        _db.PlotThreadEntryLinks.Add(new PlotThreadEntryLink(thread.Id, entry.Id));
        _db.SaveChanges();

        SaveVersion(_chapter1);
        SaveVersion(_chapter2);
    }

    private Guid NewChapter(decimal number) =>
        new CreateChapterCommandHandler(_db).Handle(new CreateChapterCommand(_seriesId, _writer.Id, number), default).Result.Value!.Id;

    private void SaveVersion(Guid chapterId)
    {
        var number = _db.ScriptVersions.Count(v => v.ChapterId == chapterId) + 1;
        _db.ScriptVersions.Add(ScriptVersion.Create(chapterId, number, null, _writer.Id, $"hash-{chapterId}-{number}", """{"rows":[]}""", 0));
        _db.SaveChanges();
    }

    private SeriesImportCommandHandlers Import(IPageRepository? pages = null) =>
        new(_db, pages ?? Mock.Of<IPageRepository>(), new ChapterCastService(_db, new ChapterCastInheritanceResolver(_db)), _uow);

    private async Task<Guid> Propose() =>
        (await new SeriesCollaborationCommandHandlers(_db).Handle(new ProposeSeriesCollaborationCommand(
            _seriesId, _writer.Id, "producer@test.com", [_chapter1], true), default)).Value!.Id;

    private Task<Result<SeriesCollaborationDto>> Accept(
        Guid id, Guid? userId = null, IPageRepository? pages = null, ReadingDirection? direction = ReadingDirection.RightToLeft) =>
        Import(pages).Handle(new AcceptSeriesCollaborationCommand(id, userId ?? _producer.Id, direction), default);

    private Task<Result<SentChapterDto>> Send(Guid chapterId, Guid? userId = null) =>
        Import().Handle(new SendChapterToStudioCommand(_seriesId, chapterId, userId ?? _writer.Id), default);

    [Fact]
    public async Task Accept_CopiesStoryBibleAndChapters_AndLeavesSourceUnchanged()
    {
        var sourceVersions = await _db.ScriptVersions.CountAsync();

        var result = await Accept(await Propose());

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Status.Should().Be(SeriesCollaborationStatus.Active);
        var series = await _db.Series.AsNoTracking().SingleAsync(s => s.Id == result.Value.StudioSeriesId);
        series.WorkspaceId.Should().Be(_studio.Id);
        series.OwnershipMode.Should().Be(SeriesOwnershipMode.CoProduced);
        series.SourceSeriesId.Should().Be(_seriesId);
        series.OriginAuthorUserId.Should().Be(_writer.Id);
        series.Synopsis.Should().Be("Giới thiệu");
        series.PipelineDefinitionId.Should().NotBeNull();

        var chapters = await _db.Chapters.AsNoTracking().Where(c => c.SeriesId == series.Id).OrderBy(c => c.ChapterNumber).ToListAsync();
        chapters.Select(c => c.SourceChapterId).Should().Equal(_chapter1, _chapter2);
        var copy1 = chapters[0];

        var entry = await _db.BibleEntries.AsNoTracking().Include(e => e.Revisions)
            .SingleAsync(e => e.SeriesBible.SeriesId == series.Id);
        entry.Name.Should().Be("Lan");
        entry.ReferenceImageUrl.Should().BeNull();
        entry.Revisions.Should().ContainSingle(r => r.ReviewStatus == BibleRevisionStatus.Draft);

        var page = await _db.Pages.AsNoTracking().SingleAsync(p => p.ChapterId == copy1.Id);
        var panel = await _db.Panels.AsNoTracking().SingleAsync(p => p.PageId == page.Id);
        panel.Id.Should().NotBe(_panelId);
        panel.Direction.Should().Be("Toàn cảnh sân trường");
        var line = await _db.ScriptLines.AsNoTracking().SingleAsync(l => l.ChapterId == copy1.Id);
        line.Id.Should().NotBe(_lineId);
        line.PanelId.Should().Be(panel.Id);
        line.Text.Should().Be("Chào cậu");
        (await _db.ScriptLineBibleLinks.AnyAsync(k => k.ScriptLineId == line.Id && k.BibleEntryId == entry.Id)).Should().BeTrue();

        var arc = await _db.StoryArcs.AsNoTracking().SingleAsync(a => a.SeriesId == series.Id);
        arc.Status.Should().Be(StoryArcStatus.Planned);
        (await _db.StoryArcChapters.AnyAsync(x => x.StoryArcId == arc.Id && x.ChapterId == copy1.Id)).Should().BeTrue();
        var thread = await _db.PlotThreads.AsNoTracking().Include(t => t.Beats).SingleAsync(t => t.SeriesId == series.Id);
        thread.OpenedInChapterId.Should().Be(copy1.Id);
        thread.Beats.Should().ContainSingle(b => b.ChapterId == copy1.Id && b.ScriptLineId == line.Id);
        (await _db.PlotThreadEntryLinks.AnyAsync(x => x.ThreadId == thread.Id && x.BibleEntryId == entry.Id)).Should().BeTrue();

        (await _db.Chapters.CountAsync(c => c.SeriesId == _seriesId)).Should().Be(3);
        (await _db.ScriptLines.SingleAsync(l => l.ChapterId == _chapter1)).Id.Should().Be(_lineId);
        (await _db.ScriptVersions.CountAsync(v => v.ChapterId == _chapter1 || v.ChapterId == _chapter2)).Should().Be(sourceVersions);
        (await _db.Chapters.SingleAsync(c => c.Id == _chapter1)).ScriptStatus.Should().Be(ScriptStatus.Draft);
        (await _db.AuditLogs.AnyAsync(a => a.Action == "SERIES_COLLABORATION_ACCEPTED" && a.WorkspaceId == _studio.Id)).Should().BeTrue();
        (await _db.Notifications.AnyAsync(n => n.UserId == _writer.Id && n.Type == NotificationType.CollaborationAccepted)).Should().BeTrue();
        _uow.ExecutionCount.Should().Be(1);
    }

    [Theory]
    [InlineData(ReadingDirection.LeftToRight)]
    [InlineData(ReadingDirection.RightToLeft)]
    public async Task Accept_UsesProducersReadingDirection_AndLeavesSourceUnchanged(ReadingDirection chosen)
    {
        var sourceDirection = (await _db.Series.AsNoTracking().SingleAsync(s => s.Id == _seriesId)).ReadingDirection;

        var result = await Accept(await Propose(), direction: chosen);

        (await _db.Series.AsNoTracking().SingleAsync(s => s.Id == result.Value!.StudioSeriesId)).ReadingDirection.Should().Be(chosen);
        (await _db.Series.AsNoTracking().SingleAsync(s => s.Id == _seriesId)).ReadingDirection.Should().Be(sourceDirection);
    }

    [Fact]
    public async Task Accept_WithoutReadingDirection_IsRejected_AndImportsNothing()
    {
        var id = await Propose();

        var result = await Accept(id, direction: null);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await _db.SeriesCollaborations.AsNoTracking().SingleAsync(c => c.Id == id)).Status.Should().Be(SeriesCollaborationStatus.Pending);
        (await _db.Series.CountAsync(s => s.SourceSeriesId == _seriesId)).Should().Be(0);
    }

    [Fact]
    public async Task Accept_EveryChapterHasSubmittedImportV1_InReview()
    {
        var result = await Accept(await Propose());

        var chapters = await _db.Chapters.AsNoTracking().Where(c => c.SeriesId == result.Value!.StudioSeriesId).ToListAsync();
        chapters.Should().HaveCount(2);
        foreach (var chapter in chapters)
        {
            var version = await _db.ScriptVersions.AsNoTracking().SingleAsync(v => v.ChapterId == chapter.Id);
            version.VersionNumber.Should().Be(1);
            version.Source.Should().Be(ScriptVersionSource.Import);
            version.SubmittedAt.Should().NotBeNull();
            chapter.ScriptStatus.Should().Be(ScriptStatus.InReview);
            chapter.LastSubmittedVersionId.Should().Be(version.Id);
            chapter.Status.Should().Be(ChapterStatus.PreProduction);
        }
        var copy1 = chapters.Single(c => c.SourceChapterId == _chapter1).Id;
        (await _db.ScriptVersions.SingleAsync(v => v.ChapterId == copy1)).LineCount.Should().Be(1);
    }

    [Fact]
    public async Task SeriesImport_AddsWriterAsMemberWithScriptSlot()
    {
        var result = await Accept(await Propose());

        (await _db.WorkspaceMembers.SingleAsync(m => m.WorkspaceId == _studio.Id && m.UserId == _writer.Id))
            .Should().Match<WorkspaceMember>(m => m.Role == WorkspaceRole.Member && m.Status == WorkspaceMemberStatus.Active);
        (await _db.SeriesWorkSlots.SingleAsync(m => m.SeriesId == result.Value!.StudioSeriesId && m.UserId == _writer.Id))
            .WorkType.Should().Be(WorkType.Script);
    }

    [Fact]
    public async Task Accept_ByNonProducer_Is404_AndWhenNotPending_Is409()
    {
        var id = await Propose();

        (await Accept(id, _writer.Id)).ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        (await Accept(id)).IsSuccess.Should().BeTrue();
        (await Accept(id)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await _db.Series.CountAsync(s => s.WorkspaceId == _studio.Id)).Should().Be(1);
    }

    [Fact]
    public async Task Accept_FailingMidway_LeavesNoStudioData()
    {
        // EF InMemory không có transaction thật: lỗi được đặt trước lần lưu đầu để kiểm phần còn chứng minh được.
        // Rollback của các lần lưu sau dựa vào UnitOfWork trên PostgreSQL (handler chạy trọn trong một ExecuteInTransactionAsync).
        var id = await Propose();
        var pages = new Mock<IPageRepository>();
        pages.Setup(p => p.SaveAsync(It.IsAny<Page>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("event store down"));

        var act = () => Accept(id, pages: pages.Object);

        await act.Should().ThrowAsync<InvalidOperationException>();
        _uow.ExecutionCount.Should().Be(1);
        (await _db.Series.CountAsync(s => s.WorkspaceId == _studio.Id)).Should().Be(0);
        (await _db.WorkspaceMembers.AnyAsync(m => m.WorkspaceId == _studio.Id && m.UserId == _writer.Id)).Should().BeFalse();
        (await _db.SeriesCollaborations.AsNoTracking().SingleAsync(c => c.Id == id)).Status.Should().Be(SeriesCollaborationStatus.Pending);
    }

    [Fact]
    public async Task SendToStudio_ImportsOnce_Then409()
    {
        (await Send(_chapter2)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "chưa có hợp tác Active");
        var studioSeriesId = (await Accept(await Propose())).Value!.StudioSeriesId;
        var later = NewChapter(4);
        SaveVersion(later);

        (await Send(later, _producer.Id)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        var sent = await Send(later);

        sent.IsSuccess.Should().BeTrue(sent.ErrorMessage);
        sent.Value!.StudioSeriesId.Should().Be(studioSeriesId!.Value);
        sent.Value.VersionNumber.Should().Be(1);
        var chapter = await _db.Chapters.AsNoTracking().SingleAsync(c => c.Id == sent.Value.StudioChapterId);
        chapter.SourceChapterId.Should().Be(later);
        chapter.ScriptStatus.Should().Be(ScriptStatus.InReview);
        (await _db.ScriptVersions.SingleAsync(v => v.ChapterId == chapter.Id)).Source.Should().Be(ScriptVersionSource.Import);

        (await Send(later)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await Send(_chapter1)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "chương đã nhập lúc chấp nhận");
    }

    [Fact]
    public async Task SendToStudio_WithoutSavedVersion_Is409()
    {
        await Accept(await Propose());
        var unsaved = NewChapter(5);

        (await Send(unsaved)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    private BibleEntry AddSourceEntry(string name, string description, BibleEntryCategory category = BibleEntryCategory.Character)
    {
        var bible = _db.SeriesBibles.Single(b => b.SeriesId == _seriesId);
        var entry = BibleEntry.Create(bible.Id, category, name, description);
        entry.AddRevision("Khởi tạo", "{}", $"hash-{name}", _writer.Id, isInitialVersion: true);
        _db.BibleEntries.Add(entry);
        _db.SaveChanges();
        return entry;
    }

    private ScriptLine AddLine(Guid chapterId, int order, string? speaker, string text)
    {
        var line = ScriptLine.Create(chapterId, order,
            kind: speaker is null ? ScriptLineKind.Action : ScriptLineKind.Dialogue, speakerLabel: speaker, text: text);
        _db.ScriptLines.Add(line);
        _db.SaveChanges();
        return line;
    }

    // WST-1 (COL-12)
    [Fact]
    public async Task Accept_LeavesChapterWithoutSavedScriptBehind_AndItCanBeSentLater()
    {
        var empty = NewChapter(4);

        var studioSeriesId = (await Accept(await Propose())).Value!.StudioSeriesId;

        (await _db.Chapters.AsNoTracking().Where(c => c.SeriesId == studioSeriesId).Select(c => c.SourceChapterId).ToListAsync())
            .Should().BeEquivalentTo(new Guid?[] { _chapter1, _chapter2 });
        SaveVersion(empty);
        var sent = await Send(empty);
        sent.IsSuccess.Should().BeTrue(sent.ErrorMessage);
    }

    // WST-2 (COL-18)
    [Fact]
    public async Task SendToStudio_CopiesTextEntriesTheChapterUses_OnlyWhenStudioLacksThem()
    {
        var studioSeriesId = (await Accept(await Propose())).Value!.StudioSeriesId!.Value;
        var studioLan = await _db.BibleEntries.AsNoTracking().SingleAsync(e => e.SeriesBible.SeriesId == studioSeriesId);
        AddSourceEntry("Hạ Vy", "Cô lái đò");
        var dock = AddSourceEntry("Bến sông", "Bến cũ", BibleEntryCategory.Location);
        AddSourceEntry("Không dùng", "Chưa xuất hiện");
        _db.BibleEntries.Single(e => e.Id == _entryId).UpdateDetails("Writer sửa ở bản gốc", "{}", null);
        var later = NewChapter(4);
        AddLine(later, 1, "Hạ Vy", "Qua sông không?");
        var action = AddLine(later, 2, null, "Bến sông vắng");
        _db.ScriptLineBibleLinks.Add(ScriptLineBibleLink.Create(action.Id, dock.Id, "Bến sông"));
        AddLine(later, 3, "Lan", "Có");
        SaveVersion(later);

        var sent = await Send(later);

        sent.IsSuccess.Should().BeTrue(sent.ErrorMessage);
        var entries = await _db.BibleEntries.AsNoTracking().Include(e => e.Revisions)
            .Where(e => e.SeriesBible.SeriesId == studioSeriesId).ToListAsync();
        entries.Select(e => e.Name).Should().BeEquivalentTo("Lan", "Hạ Vy", "Bến sông");
        var vy = entries.Single(e => e.Name == "Hạ Vy");
        vy.IsStub.Should().BeFalse();
        vy.Description.Should().Be("Cô lái đò");
        vy.Revisions.Should().OnlyContain(r => r.ReviewStatus == BibleRevisionStatus.Draft);
        entries.Single(e => e.Name == "Lan").Description.Should().Be(studioLan.Description, "mục Studio đã có giữ bản của Studio");
        var dockCopy = entries.Single(e => e.Name == "Bến sông");
        var lineIds = await _db.ScriptLines.Where(l => l.ChapterId == sent.Value!.StudioChapterId).Select(l => l.Id).ToListAsync();
        (await _db.ScriptLineBibleLinks.AnyAsync(k => lineIds.Contains(k.ScriptLineId) && k.BibleEntryId == dockCopy.Id)).Should().BeTrue();
    }

    // WST-3
    [Fact]
    public async Task StudioChapters_ReportStatePerChapter_ToTheOwnerOnly()
    {
        var empty = NewChapter(4);
        var queries = new SeriesCollaborationQueryHandlers(_db);
        Task<Result<IReadOnlyList<StudioChapterStateDto>>> States(Guid userId) =>
            queries.Handle(new GetStudioChapterStatesQuery(_seriesId, userId), default);

        (await States(_writer.Id)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "chưa có hợp tác Active");
        await Accept(await Propose());
        var later = NewChapter(5);
        SaveVersion(later);

        (await States(_producer.Id)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        var states = (await States(_writer.Id)).Value!;
        states.Select(s => (s.ChapterId, s.State)).Should().Equal(
            (_chapter1, StudioChapterState.InStudio), (_chapter2, StudioChapterState.InStudio),
            (empty, StudioChapterState.NoScript), (later, StudioChapterState.Ready));
        states[0].StudioChapterId.Should().NotBeNull();

        await Send(later);
        (await States(_writer.Id)).Value!.Last().State.Should().Be(StudioChapterState.InStudio);
    }

    // WST-4
    [Fact]
    public async Task Inbox_CountsWhatAcceptWillImport_OnlyWhilePending()
    {
        NewChapter(4);
        var id = await Propose();
        var queries = new SeriesCollaborationQueryHandlers(_db);
        async Task<SeriesCollaborationDto> Item() =>
            (await queries.Handle(new GetStudioCollaborationInboxQuery(_studio.Id, _producer.Id), default)).Value!.Single();

        var pending = await Item();
        pending.ImportChapterCount.Should().Be(2);
        pending.ImportBibleEntryCount.Should().Be(1);

        await Accept(id);
        (await Item()).ImportChapterCount.Should().BeNull();
    }
}

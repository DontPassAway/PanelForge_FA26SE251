using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Bible.Commands.AddBibleEntryRevision;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Features.Bible.Queries.GetBibleDesignQueue;
using PanelForge.Application.Features.Bible.Queries.GetPanelBible;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Bible;

public class CreateEraFromScriptTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _writerId = Guid.NewGuid();
    private readonly Guid _artistId = Guid.NewGuid();
    private readonly Guid _seriesId;
    private readonly BibleEntry _entry;
    private readonly BibleEntryRevision _baseRevision;
    private readonly Chapter _chapter1;
    private readonly Chapter _chapter2;

    public CreateEraFromScriptTests()
    {
        var workspace = StudioWorkspace.Create("Studio", Guid.NewGuid());
        var series = Series.Create(workspace.Id, "Series", ReadingDirection.RightToLeft);
        _seriesId = series.Id;
        _db.StudioWorkspaces.Add(workspace);
        _db.Series.Add(series);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(workspace.Id, _writerId, WorkspaceRole.Member),
            WorkspaceMember.Create(workspace.Id, _artistId, WorkspaceRole.Member));
        _db.SeriesMembers.AddRange(
            SeriesMember.Create(series.Id, _writerId, WorkspaceRole.Artist),
            SeriesMember.Create(series.Id, _artistId, WorkspaceRole.Artist));

        var bible = SeriesBible.Create(series.Id, workspace.Id, "Bible");
        _entry = bible.AddEntry(BibleEntryCategory.Character, "CHR-01", "Akira", "Hero");
        _baseRevision = _entry.AddRevision(
            "Initial", "{}", "base-hash", authorId: _writerId, isInitialVersion: true, stageName: "Default");
        _db.SeriesBibles.Add(bible);
        _db.BibleEntries.Add(_entry);
        _db.BibleEntryRevisions.Add(_baseRevision);

        _chapter1 = Chapter.Create(series.Id, 1, "Chapter 1");
        _chapter2 = Chapter.Create(series.Id, 2, "Chapter 2");
        _db.Chapters.AddRange(_chapter1, _chapter2);
        _db.ChapterBibleBindings.AddRange(
            ChapterBibleBinding.Create(_chapter1.Id, _entry.Id, _baseRevision.Id, ChapterBibleBindingSource.Speaker),
            ChapterBibleBinding.Create(_chapter2.Id, _entry.Id, _baseRevision.Id, ChapterBibleBindingSource.Speaker));
        _db.SaveChanges();
    }

    private AddBibleEntryRevisionCommand Command(
        string stageName,
        Guid? chapterId = null,
        string? bindTo = null,
        Guid? userId = null) => new(
            _seriesId,
            _entry.Id,
            userId ?? _writerId,
            "New era",
            StageName: stageName,
            ChapterId: chapterId,
            IsNewVariant: true,
            BindTo: bindTo);

    private AddBibleEntryRevisionCommandHandler Handler(bool authorized = true)
    {
        var auth = new Mock<IWorkspaceAuthorizationService>();
        auth.Setup(x => x.HasSeriesRoleAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<WorkspaceRole[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(authorized);
        return new AddBibleEntryRevisionCommandHandler(
            _db,
            Mock.Of<IAssetStorage>(),
            auth.Object,
            new ChapterCastInheritanceResolver(_db));
    }

    [Fact]
    public async Task BindToChapter_CreatesDraftAndRecomputesLaterInheritance()
    {
        var result = await Handler().Handle(Command("Timeskip", _chapter1.Id, "chapter"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.ReviewStatus.Should().Be(BibleRevisionStatus.Draft);
        var bindings = await _db.ChapterBibleBindings.OrderBy(x => x.ChapterId).ToListAsync();
        bindings.Should().OnlyContain(x => x.BoundRevisionId == result.Value.Id);
        (await _db.ChapterBibleBindings.SingleAsync(x => x.ChapterId == _chapter1.Id)).ChosenByWriter.Should().BeTrue();
        (await _db.ChapterBibleBindings.SingleAsync(x => x.ChapterId == _chapter2.Id)).ChosenByWriter.Should().BeFalse();
    }

    [Fact]
    public async Task InvalidChapterFrozenDuplicateAndUnauthorized_AreRejectedWithoutOrphanRevision()
    {
        var originalCount = await _db.BibleEntryRevisions.CountAsync();
        (await Handler().Handle(Command("Foreign", Guid.NewGuid(), "chapter"), default)).ErrorCode.Should().Be(ResultErrorCodes.NotFound);

        var frozen = Chapter.Create(_seriesId, 3, "Frozen");
        frozen.SubmitScript(_writerId);
        frozen.StartProduction(_writerId, "hash");
        _db.Chapters.Add(frozen);
        await _db.SaveChangesAsync();
        (await Handler().Handle(Command("Frozen era", frozen.Id, "panel"), default)).ErrorCode.Should().Be(ResultErrorCodes.ScriptFrozen);
        (await Handler().Handle(Command("Default", _chapter1.Id, "panel"), default)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await Handler(false).Handle(Command("Forbidden"), default)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        (await _db.BibleEntryRevisions.CountAsync()).Should().Be(originalCount);
    }

    [Fact]
    public async Task BindToPanel_CreatesDraftWithoutChangingChapterBindings()
    {
        var result = await Handler().Handle(Command("Child", _chapter1.Id, "panel"), default);

        result.IsSuccess.Should().BeTrue();
        (await _db.ChapterBibleBindings.ToListAsync()).Should().OnlyContain(x => x.BoundRevisionId == _baseRevision.Id);
    }

    [Fact]
    public async Task NewVariant_NotifiesWriterAndProducerOnceAndPreservesProductionBindings()
    {
        var workspace = await _db.StudioWorkspaces.SingleAsync();
        var writer = Guid.NewGuid();
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(workspace.Id, writer, WorkspaceRole.Member));
        _db.SeriesMembers.Add(SeriesMember.Create(_seriesId, writer, WorkspaceRole.Writer));
        var extra = Chapter.Create(_seriesId, 2.5m, "Interlude");
        _db.Chapters.Add(extra);
        _db.ChapterBibleBindings.Add(ChapterBibleBinding.Create(extra.Id, _entry.Id, _baseRevision.Id, ChapterBibleBindingSource.Speaker));
        foreach (var chapter in new[] { _chapter2, extra })
        {
            chapter.SubmitScript(_writerId);
            chapter.StartProduction(_writerId, "hash");
        }
        await _db.SaveChangesAsync();

        var result = await Handler().Handle(Command("Child", _chapter1.Id, "chapter"), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var notices = await _db.Notifications.Where(n => n.Title == "Có thời kỳ mới của Akira").ToListAsync();
        notices.Select(n => n.UserId).Should().BeEquivalentTo(new[] { workspace.OwnerId, writer });
        notices.Should().OnlyContain(n => n.Message.Contains("2, 2.5"));
        (await _db.ChapterBibleBindings.Where(b => b.ChapterId != _chapter1.Id).ToListAsync())
            .Should().OnlyContain(b => b.BoundRevisionId == _baseRevision.Id);
    }

    [Fact]
    public async Task NewVariant_NotifiesSeriesArtistsExceptCreator()
    {
        await Handler().Handle(Command("Child", _chapter1.Id, "panel"), default);

        var notifications = await _db.Notifications.ToListAsync();
        notifications.Should().ContainSingle(x => x.UserId == _artistId);
        notifications.Should().NotContain(x => x.UserId == _writerId);
        notifications.Single().Title.Should().Be("Cần vẽ tạo hình: Akira – Child");
        notifications.Single().Message.Should().Be("Writer thêm thời kỳ mới cho Chương 1.");
    }

    [Fact]
    public async Task NewVariant_EntryAssignedToArtist_NotifiesOnlyAssignee()
    {
        var assigneeId = Guid.NewGuid();
        var workspaceId = await _db.Series.Where(s => s.Id == _seriesId).Select(s => s.WorkspaceId).SingleAsync();
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(workspaceId, assigneeId, WorkspaceRole.Member));
        _db.SeriesMembers.Add(SeriesMember.Create(_seriesId, assigneeId, WorkspaceRole.Artist));
        _entry.SetDesignAssignee(assigneeId, null, Guid.NewGuid());
        await _db.SaveChangesAsync();

        await Handler().Handle(Command("Child", _chapter1.Id, "panel"), default);

        var notifications = await _db.Notifications.ToListAsync();
        notifications.Should().ContainSingle(x => x.UserId == assigneeId);
        notifications.Should().NotContain(x => x.UserId == _artistId);
    }

    [Fact]
    public async Task DesignQueue_IncludesPanelUsagesAndMergesWaitingChapters()
    {
        var created = await Handler().Handle(Command("Child", _chapter1.Id, "panel"), default);
        var panel = AddPanelUsage(_chapter1, created.Value!.Id, addDialogue: false);
        await _db.SaveChangesAsync();

        var result = await new GetBibleDesignQueueQueryHandler(_db).Handle(new(_seriesId), default);

        var item = result.Value!.Single(x => x.RevisionId == created.Value.Id);
        item.PanelUsages.Should().ContainSingle().Which.Should().Be(new DesignQueuePanelUsageDto(1, 1, panel.PanelNumber));
        item.WaitingChapterNumbers.Should().Contain(1);
    }

    [Fact]
    public async Task GetPanelBible_MarksPanelStageAndChapterStage()
    {
        var created = await Handler().Handle(Command("Child", _chapter1.Id, "panel"), default);
        var panelStage = AddPanelUsage(_chapter1, created.Value!.Id, addDialogue: true);
        var chapterStage = AddPanel(_chapter1, addDialogue: true);
        await _db.SaveChangesAsync();

        var handler = new GetPanelBibleQueryHandler(_db);
        (await handler.Handle(new(panelStage.Id), default)).Value!.Single().IsPanelStage.Should().BeTrue();
        (await handler.Handle(new(chapterStage.Id), default)).Value!.Single().IsPanelStage.Should().BeFalse();
    }

    [Fact]
    public async Task InvalidBindTo_IsValidationError()
    {
        var result = await Handler().Handle(Command("Child", _chapter1.Id, "scene"), default);
        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    private Panel AddPanelUsage(Chapter chapter, Guid revisionId, bool addDialogue)
    {
        var panel = AddPanel(chapter, addDialogue);
        _db.PanelBibleVariants.Add(PanelBibleVariant.Create(panel.Id, _entry.Id, revisionId, _writerId));
        return panel;
    }

    private Panel AddPanel(Chapter chapter, bool addDialogue)
    {
        var page = Page.CreateNew(chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
        var panel = Panel.Create(page.Id, _db.Panels.Local.Count + 1, _db.Panels.Local.Count + 1);
        _db.Pages.Add(page);
        _db.Panels.Add(panel);
        if (addDialogue)
        {
            var line = ScriptLine.Create(chapter.Id, 1, "Hello", null, speakerLabel: _entry.Name);
            line.AssignToPanel(panel.Id);
            _db.ScriptLines.Add(line);
        }
        return panel;
    }
}

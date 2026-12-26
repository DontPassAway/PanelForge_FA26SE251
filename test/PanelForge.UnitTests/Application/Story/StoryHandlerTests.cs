using PanelForge.Application.Features.Story.Common;
using FluentAssertions;
using PanelForge.Application.Features.Story.Commands.ChapterSummaries;
using PanelForge.Application.Features.AiAgents.Commands.RunChapterRecap;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Story.Commands.AssignChapterToArcs;
using PanelForge.Application.Features.Story.Commands.CloseStoryArc;
using PanelForge.Application.Features.Story.Commands.CreateStoryArc;
using PanelForge.Application.Features.Story.Commands.ReopenStoryArc;
using PanelForge.Application.Features.Story.Commands.ReorderStoryArcs;
using PanelForge.Application.Features.Story.Commands.UpdateChapterStoryTime;
using PanelForge.Application.Features.Story.Commands.UpdateStoryArc;
using PanelForge.Application.Features.Story.Models;
using PanelForge.Application.Features.Story.Queries.GetStoryOutline;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Story;

/// <summary>Spec V3 §3, §7.8 (phần P0): ma trận quyền, token cũ → 409, hình dạng outline.</summary>
public class StoryHandlerTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _writerId = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly Guid _artistId = Guid.NewGuid();
    private readonly Guid _outsiderId = Guid.NewGuid();
    private readonly Series _series;
    private readonly Chapter _ch1;
    private readonly Chapter _ch2;

    public StoryHandlerTests()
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
            WorkspaceMember.Create(workspace.Id, _outsiderId, WorkspaceRole.Member));
        _db.SeriesMembers.AddRange(
            SeriesMember.Create(_series.Id, _writerId, WorkspaceRole.Writer),
            SeriesMember.Create(_series.Id, _editorId, WorkspaceRole.Editor),
            SeriesMember.Create(_series.Id, _artistId, WorkspaceRole.Artist));
        _ch1 = Chapter.Create(_series.Id, 1, "Mở đầu");
        _ch2 = Chapter.Create(_series.Id, 2, "Gặp gỡ");
        var archived = Chapter.Create(_series.Id, 3);
        archived.Archive(_producerId, DateTime.UtcNow);
        _db.Chapters.AddRange(_ch1, _ch2, archived);
        _db.SaveChanges();
    }

    private WorkspaceAuthorizationService Auth => new(_db);

    private Task<Result<StoryArcDto>> Create(Guid userId, string title = "Arc 1") =>
        new CreateStoryArcCommandHandler(_db, Auth).Handle(new CreateStoryArcCommand(_series.Id, userId, title, "Mục tiêu"), default);

    private async Task<StoryArcDto> CreateOk(string title = "Arc 1") => (await Create(_writerId, title)).Value!;

    [Fact]
    public async Task Summary_RequiresFrozenVersionForContentEditors()
    {
        var handler = new SaveChapterSummaryCommandHandler(_db, Auth);
        var cmd = new SaveChapterSummaryCommand(_series.Id, _ch1.Id, _editorId, "Recap", ChapterSummarySource.Manual, null, null);
        (await handler.Handle(cmd, default)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await handler.Handle(cmd with { UserId = _writerId }, default)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        var draft = new RunChapterRecapCommandHandler(_db, Auth, null!, null!, null!, null!);
        (await draft.Handle(new(_series.Id, _ch1.Id, _writerId), default)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task Summary_CreateUpdateAndOutline_UseFrozenVersionAndToken()
    {
        var version = Guid.NewGuid();
        _ch1.SubmitScript(_writerId, version);
        _ch1.StartProduction(_producerId, null, version);
        await _db.SaveChangesAsync();
        var handler = new SaveChapterSummaryCommandHandler(_db, Auth);
        var cmd = new SaveChapterSummaryCommand(_series.Id, _ch1.Id, _writerId, "  Recap  ", ChapterSummarySource.Manual, null, null);
        (await handler.Handle(cmd with { Source = ChapterSummarySource.AiAccepted, SuggestionId = Guid.NewGuid() }, default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        var created = (await handler.Handle(cmd, default)).Value!;
        created.Text.Should().Be("Recap");
        created.ScriptVersionId.Should().Be(version);
        (await handler.Handle(cmd with { RowVersion = created.RowVersion + 1 }, default)).ErrorCode.Should().Be(ResultErrorCodes.StaleData);
        var updated = (await handler.Handle(cmd with { RowVersion = created.RowVersion, Text = "Edited" }, default)).Value!;
        updated.IsStale.Should().BeFalse();
        _db.Entry(_ch1).Property(c => c.FrozenScriptVersionId).CurrentValue = Guid.NewGuid();
        await _db.SaveChangesAsync();
        var outline = (await new GetStoryOutlineQueryHandler(_db, Auth).Handle(new(_series.Id, _writerId), default)).Value!;
        var summary = outline.Chapters.Single(c => c.Id == _ch1.Id).Summary!;
        summary.Text.Should().Be("Edited");
        summary.IsStale.Should().BeTrue();
        outline.Chapters.Single(c => c.Id == _ch2.Id).Summary.Should().BeNull();
        _db.StoryRevisions.Count(r => r.TargetType == StoryTargetType.Summary).Should().Be(2);
    }

    [Fact]
    public void Summary_RejectsInvalidTextAndSource()
    {
        var summary = new ChapterSummary(_ch1.Id, Guid.NewGuid(), " first ", ChapterSummarySource.Manual, null, _writerId);
        foreach (var invalid in new[] { "", " ", new string('x', 2001) })
            Assert.Throws<ArgumentException>(() => summary.Update(Guid.NewGuid(), invalid, ChapterSummarySource.Manual, null, _writerId));
        Assert.Throws<ArgumentException>(() => summary.Update(Guid.NewGuid(), "second", ChapterSummarySource.AiAccepted, null, _writerId));
        summary.Text.Should().Be("first");
    }

    [Fact]
    public async Task Create_ByWriter_AppendsPlannedArc()
    {
        var a1 = await CreateOk("A");
        var a2 = await CreateOk("B");
        a1.Status.Should().Be(StoryArcStatus.Planned);
        (a1.Order, a2.Order).Should().Be((1, 2));
    }

    [Theory]
    [MemberData(nameof(NonWriters))]
    public async Task StoryCommands_EnforceContentAndStatusPermissions(string who)
    {
        var userId = UserOf(who);
        var arc = await CreateOk();

        (await Create(userId)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await new UpdateStoryArcCommandHandler(_db, Auth).Handle(
            new UpdateStoryArcCommand(_series.Id, arc.Id, userId, "X", null, arc.RowVersion), default))
            .IsSuccess.Should().Be(who is "producer" or "editor");
        (await new ReorderStoryArcsCommandHandler(_db, Auth).Handle(
            new ReorderStoryArcsCommand(_series.Id, userId, [new(arc.Id, arc.RowVersion)]), default))
            .IsSuccess.Should().Be(who is "producer" or "editor");
        (await new CloseStoryArcCommandHandler(_db, Auth).Handle(
            new CloseStoryArcCommand(_series.Id, arc.Id, userId, arc.RowVersion), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await new ReopenStoryArcCommandHandler(_db, Auth).Handle(
            new ReopenStoryArcCommand(_series.Id, arc.Id, userId, "lý do", arc.RowVersion), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await new UpdateChapterStoryTimeCommandHandler(_db, Auth).Handle(
            new UpdateChapterStoryTimeCommand(_series.Id, _ch1.Id, userId, 1, "x", _ch1.RowVersion), default))
            .IsSuccess.Should().Be(who is "producer" or "editor");
    }

    [Fact]
    public async Task StoryRevision_RevertAndCommentPermissions()
    {
        var arc = await CreateOk("Original");
        _db.Notifications.Should().BeEmpty();
        var edit = await new UpdateStoryArcCommandHandler(_db, Auth).Handle(
            new(_series.Id, arc.Id, _editorId, "Edited", null, arc.RowVersion), default);
        edit.IsSuccess.Should().BeTrue();
        _db.Notifications.Single().UserId.Should().Be(_writerId);
        var revision = _db.StoryRevisions.Single(r => r.ChangedBy == _editorId);
        var revert = new RevertStoryRevisionHandler(_db, Auth);
        (await revert.Handle(new(_series.Id, _writerId, revision.Id, edit.Value!.RowVersion + 1), default)).ErrorCode.Should().Be(ResultErrorCodes.StaleData);
        var restored = await revert.Handle(new(_series.Id, _writerId, revision.Id, edit.Value.RowVersion), default);
        restored.Value!.RevertOfRevisionId.Should().Be(revision.Id);
        _db.StoryArcs.Single().Title.Should().Be("Original");
        _db.StoryRevisions.Count().Should().Be(3);
        var comments = new StoryDiscussionHandlers(_db, Auth);
        var publisher = Guid.NewGuid();
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_series.WorkspaceId, publisher, WorkspaceRole.Publisher));
        await _db.SaveChangesAsync();
        (await comments.Handle(new AddStoryComment(_series.Id, publisher, StoryTargetType.Arc, arc.Id, "Question", null), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        var root = (await comments.Handle(new AddStoryComment(_series.Id, _artistId, StoryTargetType.Arc, arc.Id, "Question", null), default)).Value!;
        var reply = (await comments.Handle(new AddStoryComment(_series.Id, _editorId, default, default, "Reply", root.Id), default)).Value!;
        (await comments.Handle(new AddStoryComment(_series.Id, _writerId, default, default, "Nested", reply.Id), default)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await comments.Handle(new ResolveStoryComment(_series.Id, _editorId, root.Id), default)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await comments.Handle(new ResolveStoryComment(_series.Id, _artistId, root.Id), default)).Value!.ResolvedBy.Should().Be(_artistId);
    }

    public static TheoryData<string> NonWriters => new() { "producer", "editor", "artist", "outsider" };

    private Guid UserOf(string who) => who switch
    {
        "producer" => _producerId,
        "editor" => _editorId,
        "artist" => _artistId,
        "writer" => _writerId,
        _ => _outsiderId
    };

    [Theory]
    [InlineData("producer", true)]
    [InlineData("writer", true)]
    [InlineData("editor", true)]
    [InlineData("outsider", false)]
    public async Task AssignChapter_ProducerOrWriterOnly(string who, bool allowed)
    {
        var arc = await CreateOk();
        var result = await new AssignChapterToArcsCommandHandler(_db, Auth).Handle(
            new AssignChapterToArcsCommand(_series.Id, _ch1.Id, UserOf(who), [arc.Id], _ch1.RowVersion), default);

        if (allowed) result.Value!.ArcIds.Should().Equal(arc.Id);
        else result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Theory]
    [InlineData("producer", true)]
    [InlineData("artist", true)]
    [InlineData("editor", true)]
    [InlineData("outsider", false)]
    public async Task Outline_ReadBySeriesMembersAndProducer(string who, bool allowed)
    {
        var result = await new GetStoryOutlineQueryHandler(_db, Auth).Handle(new GetStoryOutlineQuery(_series.Id, UserOf(who)), default);
        if (allowed) result.IsSuccess.Should().BeTrue();
        else result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task StaleTokens_Return409()
    {
        var arc = await CreateOk();
        var stale = arc.RowVersion + 1;

        (await new UpdateStoryArcCommandHandler(_db, Auth).Handle(
            new UpdateStoryArcCommand(_series.Id, arc.Id, _writerId, "X", null, stale), default))
            .ErrorCode.Should().Be(ResultErrorCodes.StaleData);
        (await new ReorderStoryArcsCommandHandler(_db, Auth).Handle(
            new ReorderStoryArcsCommand(_series.Id, _writerId, [new(arc.Id, stale)]), default))
            .ErrorCode.Should().Be(ResultErrorCodes.StaleData);
        (await new CloseStoryArcCommandHandler(_db, Auth).Handle(
            new CloseStoryArcCommand(_series.Id, arc.Id, _writerId, stale), default))
            .ErrorCode.Should().Be(ResultErrorCodes.StaleData);
        (await new AssignChapterToArcsCommandHandler(_db, Auth).Handle(
            new AssignChapterToArcsCommand(_series.Id, _ch1.Id, _writerId, [arc.Id], _ch1.RowVersion + 1), default))
            .ErrorCode.Should().Be(ResultErrorCodes.StaleData);
        (await new UpdateChapterStoryTimeCommandHandler(_db, Auth).Handle(
            new UpdateChapterStoryTimeCommand(_series.Id, _ch1.Id, _writerId, 1, null, _ch1.RowVersion + 1), default))
            .ErrorCode.Should().Be(ResultErrorCodes.StaleData);
    }

    [Fact]
    public async Task Reorder_WithMissingArc_Returns409_AndFullSetReorders()
    {
        var a = await CreateOk("A");
        var b = await CreateOk("B");
        var handler = new ReorderStoryArcsCommandHandler(_db, Auth);

        (await handler.Handle(new ReorderStoryArcsCommand(_series.Id, _writerId, [new(b.Id, b.RowVersion)]), default))
            .ErrorCode.Should().Be(ResultErrorCodes.StaleData);

        var ok = await handler.Handle(
            new ReorderStoryArcsCommand(_series.Id, _writerId, [new(b.Id, b.RowVersion), new(a.Id, a.RowVersion)]), default);
        ok.Value!.Select(x => (x.Title, x.Order)).Should().Equal(("B", 1), ("A", 2));
        _db.StoryRevisions.Count().Should().Be(4);
    }

    [Fact]
    public async Task Close_WithUnfrozenChapter_Returns409()
    {
        var arc = await CreateOk();
        await new AssignChapterToArcsCommandHandler(_db, Auth).Handle(
            new AssignChapterToArcsCommand(_series.Id, _ch1.Id, _writerId, [arc.Id], _ch1.RowVersion), default);

        (await new CloseStoryArcCommandHandler(_db, Auth).Handle(
            new CloseStoryArcCommand(_series.Id, arc.Id, _writerId, arc.RowVersion), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task Close_AllFrozen_ThenReopenWithReason()
    {
        var arc = await CreateOk();
        await new AssignChapterToArcsCommandHandler(_db, Auth).Handle(
            new AssignChapterToArcsCommand(_series.Id, _ch1.Id, _writerId, [arc.Id], _ch1.RowVersion), default);
        _ch1.SubmitScript(_writerId);
        _ch1.StartProduction(_producerId, "hash");
        await _db.SaveChangesAsync();

        var closed = await new CloseStoryArcCommandHandler(_db, Auth).Handle(
            new CloseStoryArcCommand(_series.Id, arc.Id, _writerId, arc.RowVersion), default);
        closed.Value!.Status.Should().Be(StoryArcStatus.Closed);

        // Đổi chương của arc đã đóng phải mở lại trước
        (await new AssignChapterToArcsCommandHandler(_db, Auth).Handle(
            new AssignChapterToArcsCommand(_series.Id, _ch1.Id, _writerId, [], _ch1.RowVersion), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        var reopen = new ReopenStoryArcCommandHandler(_db, Auth);
        (await reopen.Handle(new ReopenStoryArcCommand(_series.Id, arc.Id, _writerId, "", closed.Value.RowVersion), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await reopen.Handle(new ReopenStoryArcCommand(_series.Id, arc.Id, _writerId, "Thêm ngoại truyện", closed.Value.RowVersion), default))
            .Value!.Status.Should().Be(StoryArcStatus.Active);
        _db.StoryRevisions.Count(r => r.TargetId == arc.Id).Should().Be(3);
    }

    [Fact]
    public async Task Assign_ArcOfOtherSeries_IsValidationError()
    {
        var other = StoryArc.Create(Guid.NewGuid(), "Khác", null, 1);
        _db.StoryArcs.Add(other);
        await _db.SaveChangesAsync();

        (await new AssignChapterToArcsCommandHandler(_db, Auth).Handle(
            new AssignChapterToArcsCommand(_series.Id, _ch1.Id, _writerId, [other.Id], _ch1.RowVersion), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task Outline_ListsArcsInOrder_ChaptersWithArcsAndStoryTime_SkipsArchived()
    {
        var a = await CreateOk("A");
        var b = await CreateOk("B");
        var assign = new AssignChapterToArcsCommandHandler(_db, Auth);
        await assign.Handle(new AssignChapterToArcsCommand(_series.Id, _ch2.Id, _producerId, [b.Id, a.Id], _ch2.RowVersion), default);
        await assign.Handle(new AssignChapterToArcsCommand(_series.Id, _ch1.Id, _writerId, [a.Id], _ch1.RowVersion), default);
        await new UpdateChapterStoryTimeCommandHandler(_db, Auth).Handle(
            new UpdateChapterStoryTimeCommand(_series.Id, _ch2.Id, _writerId, 1, "Mười năm trước", _ch2.RowVersion), default);

        var outline = (await new GetStoryOutlineQueryHandler(_db, Auth).Handle(
            new GetStoryOutlineQuery(_series.Id, _editorId), default)).Value!;

        outline.Arcs.Select(x => x.Title).Should().Equal("A", "B");
        outline.Arcs[0].ChapterIds.Should().Equal(_ch1.Id, _ch2.Id);
        outline.Arcs[1].ChapterIds.Should().Equal(_ch2.Id);
        outline.Chapters.Select(c => c.ChapterNumber).Should().Equal(1m, 2m);
        var ch2 = outline.Chapters[1];
        ch2.ArcIds.Should().Equal(a.Id, b.Id);
        (ch2.InStoryOrder, ch2.StoryTimeLabel).Should().Be((1, "Mười năm trước"));
        outline.Chapters[0].InStoryOrder.Should().BeNull();
        _db.StoryRevisions.Count(r => r.TargetType == StoryTargetType.Chapter).Should().Be(3);
    }
}

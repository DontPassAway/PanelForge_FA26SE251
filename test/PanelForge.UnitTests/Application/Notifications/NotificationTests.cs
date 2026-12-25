using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Notifications.Commands.MarkNotificationsRead;
using PanelForge.Application.Features.Notifications.Commands.TrashNotification;
using PanelForge.Application.Features.Notifications.Queries.GetMyNotifications;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using SeriesEntity = PanelForge.Domain.Entities.Content.Series;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Notifications;

/// <summary>UC-14: người dùng chỉ thấy và đánh dấu đọc thông báo của chính mình.</summary>
public class NotificationTests
{
    private readonly Guid _me = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly List<Notification> _rows = [];
    private readonly List<Chapter> _chapters = [];
    private readonly List<SeriesEntity> _series = [];
    private readonly List<StudioWorkspace> _workspaces = [];
    private readonly Mock<IPanelForgeDbContext> _db = new();

    public NotificationTests()
    {
        _db.Setup(d => d.Notifications).Returns(DbSetMockHelper.CreateDbSetMock(_rows));
        _db.Setup(d => d.Chapters).Returns(DbSetMockHelper.CreateDbSetMock(_chapters));
        _db.Setup(d => d.Series).Returns(DbSetMockHelper.CreateDbSetMock(_series));
        _db.Setup(d => d.StudioWorkspaces).Returns(DbSetMockHelper.CreateDbSetMock(_workspaces));
        _db.Setup(d => d.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
    }

    /// <summary>Chương trong một bộ truyện/Studio mới; cờ xoá mềm đặt theo tham số.</summary>
    private Guid NewChapter(bool chapterDeleted = false, bool seriesDeleted = false, bool workspaceDeleted = false)
    {
        var workspace = StudioWorkspace.Create("Studio", _me);
        workspace.IsDeleted = workspaceDeleted;
        var series = SeriesEntity.Create(workspace.Id, "Truyện", ReadingDirection.LeftToRight);
        series.IsDeleted = seriesDeleted;
        var chapter = Chapter.Create(series.Id, 1, "Chương");
        chapter.IsDeleted = chapterDeleted;
        _workspaces.Add(workspace);
        _series.Add(series);
        _chapters.Add(chapter);
        return chapter.Id;
    }

    [Fact]
    public async Task List_HidesNotifications_OfDeletedChapterSeriesOrStudio()
    {
        Add(_me, "không gắn chương");
        Guid?[] chapters =
        [
            NewChapter(),
            NewChapter(chapterDeleted: true),
            NewChapter(seriesDeleted: true),
            NewChapter(workspaceDeleted: true),
        ];
        string[] titles = ["còn", "chương xoá", "truyện xoá", "studio xoá"];
        for (var i = 0; i < chapters.Length; i++)
            _rows.Add(Notification.Create(_me, NotificationType.AssignmentApproved, titles[i], "m", chapterId: chapters[i]));

        var result = await new GetMyNotificationsQueryHandler(_db.Object)
            .Handle(new GetMyNotificationsQuery(_me), CancellationToken.None);

        result.Value!.Items.Select(i => i.Title).Should().BeEquivalentTo("không gắn chương", "còn");
        result.Value.TotalCount.Should().Be(2);
        result.Value.UnreadCount.Should().Be(2);
    }

    private Notification Add(Guid user, string title = "t")
    {
        var n = Notification.Create(user, NotificationType.AssignmentAssigned, title, "nội dung");
        _rows.Add(n);
        return n;
    }

    [Fact]
    public async Task List_ReturnsOnlyMine_WithUnreadCount()
    {
        Add(_me, "a");
        Add(_me, "b").MarkRead();
        Add(_other, "của người khác");

        var result = await new GetMyNotificationsQueryHandler(_db.Object)
            .Handle(new GetMyNotificationsQuery(_me), CancellationToken.None);

        result.Value!.TotalCount.Should().Be(2);
        result.Value.UnreadCount.Should().Be(1);
        result.Value.Items.Select(i => i.Title).Should().BeEquivalentTo("a", "b");
    }

    [Fact]
    public async Task List_UnreadOnly_FiltersReadOnes_AndClampsPageSize()
    {
        Add(_me, "a");
        Add(_me, "b").MarkRead();

        var result = await new GetMyNotificationsQueryHandler(_db.Object)
            .Handle(new GetMyNotificationsQuery(_me, UnreadOnly: true, PageIndex: 0, PageSize: 1000), CancellationToken.None);

        result.Value!.Items.Should().ContainSingle().Which.Title.Should().Be("a");
        result.Value.TotalCount.Should().Be(1);
        result.Value.PageIndex.Should().Be(1);
        result.Value.PageSize.Should().Be(50);
    }

    [Fact]
    public async Task MarkOne_Mine_SetsReadAt()
    {
        var n = Add(_me);

        var result = await new MarkNotificationsReadCommandHandler(_db.Object)
            .Handle(new MarkNotificationsReadCommand(_me, n.Id), CancellationToken.None);

        result.Value.Should().Be(1);
        n.ReadAt.Should().NotBeNull();
        _db.Verify(d => d.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task MarkOne_BelongingToSomeoneElse_IsNotFound_AndUntouched()
    {
        var theirs = Add(_other);

        var result = await new MarkNotificationsReadCommandHandler(_db.Object)
            .Handle(new MarkNotificationsReadCommand(_me, theirs.Id), CancellationToken.None);

        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        theirs.ReadAt.Should().BeNull();
    }

    [Fact]
    public async Task MarkUnread_ClearsReadTime()
    {
        var n = Add(_me);
        n.MarkRead();

        var result = await new MarkNotificationUnreadCommandHandler(_db.Object)
            .Handle(new MarkNotificationUnreadCommand(_me, n.Id), CancellationToken.None);

        result.Value.Should().Be(1);
        n.ReadAt.Should().BeNull();
        _db.Verify(d => d.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task MarkUnread_BelongingToSomeoneElse_IsNotFound_AndUntouched()
    {
        var theirs = Add(_other);
        theirs.MarkRead();

        var result = await new MarkNotificationUnreadCommandHandler(_db.Object)
            .Handle(new MarkNotificationUnreadCommand(_me, theirs.Id), CancellationToken.None);

        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        theirs.ReadAt.Should().NotBeNull();
    }

    [Fact]
    public async Task MarkAll_MarksOnlyMyUnread()
    {
        var a = Add(_me);
        var b = Add(_me);
        var theirs = Add(_other);

        var result = await new MarkNotificationsReadCommandHandler(_db.Object)
            .Handle(new MarkNotificationsReadCommand(_me), CancellationToken.None);

        result.Value.Should().Be(2);
        a.ReadAt.Should().NotBeNull();
        b.ReadAt.Should().NotBeNull();
        theirs.ReadAt.Should().BeNull();
    }

    [Fact]
    public async Task MarkAll_NothingUnread_DoesNotSave()
    {
        Add(_me).MarkRead();

        var result = await new MarkNotificationsReadCommandHandler(_db.Object)
            .Handle(new MarkNotificationsReadCommand(_me), CancellationToken.None);

        result.Value.Should().Be(0);
        _db.Verify(d => d.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void MarkRead_IsIdempotent_KeepsFirstReadTime()
    {
        var n = Add(_me);
        n.MarkRead();
        var first = n.ReadAt;

        n.MarkRead();

        n.ReadAt.Should().Be(first);
    }

    [Fact]
    public async Task Trash_HidesFromList_ShowsInTrash_AndKeepsUnreadCountClean()
    {
        var keep = Add(_me, "giữ");
        var gone = Add(_me, "xoá");

        var trashed = await new TrashNotificationCommandHandler(_db.Object)
            .Handle(new TrashNotificationCommand(_me, gone.Id), CancellationToken.None);
        trashed.Value.Should().BeTrue();
        gone.IsDeleted.Should().BeTrue();

        var handler = new GetMyNotificationsQueryHandler(_db.Object);
        var inbox = await handler.Handle(new GetMyNotificationsQuery(_me), CancellationToken.None);
        inbox.Value!.Items.Should().ContainSingle().Which.Id.Should().Be(keep.Id);
        inbox.Value.UnreadCount.Should().Be(1);

        var bin = await handler.Handle(new GetMyNotificationsQuery(_me, Trashed: true), CancellationToken.None);
        bin.Value!.Items.Should().ContainSingle().Which.DeletedAt.Should().NotBeNull();

        await new TrashNotificationCommandHandler(_db.Object)
            .Handle(new TrashNotificationCommand(_me, gone.Id, Restore: true), CancellationToken.None);
        gone.IsDeleted.Should().BeFalse();
        gone.DeletedAt.Should().BeNull();
    }

    [Fact]
    public async Task Trash_SomeoneElses_IsNotFound_AndUntouched()
    {
        var theirs = Add(_other);

        var result = await new TrashNotificationCommandHandler(_db.Object)
            .Handle(new TrashNotificationCommand(_me, theirs.Id), CancellationToken.None);

        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        theirs.IsDeleted.Should().BeFalse();
    }

    [Fact]
    public async Task List_CompletesReminders_OnlyWhenWhatTheyRemindAboutIsGone()
    {
        var chapter = NewChapter();
        var clearChapter = NewChapter();
        StageTaskLot Lot() => StageTaskLot.Create(Guid.NewGuid(), chapter, Guid.NewGuid(), _other, WorkspaceRole.Artist, Guid.NewGuid(), null, DateTime.UtcNow.AddDays(-2));
        var (doneLot, openLot) = (Lot(), Lot());
        StageTask Cell(StageTaskLot lot, bool approved)
        {
            var t = StageTask.Create(Guid.NewGuid(), chapter, Guid.NewGuid(), Guid.NewGuid());
            t.AssignTo(lot.Id, prerequisitesApproved: true);
            if (!approved) return t;
            t.Start(prerequisitesApproved: true);
            t.Submit(null, isApprovalGate: false);
            return t;
        }
        _db.Setup(d => d.StageTasks).Returns(DbSetMockHelper.CreateDbSetMock(new List<StageTask>
        {
            Cell(doneLot, approved: true), Cell(openLot, approved: true), Cell(openLot, approved: false),
        }));
        // Người nhận là Producer, không giữ ô nào: vẫn phải xét theo lô.
        var lotDone = TaskGridNotifications.LotDue(_me, doneLot, 1, overdue: true);
        var lotEscalated = TaskGridNotifications.LotEscalated(_me, doneLot, 24);
        var lotOpen = TaskGridNotifications.LotDue(_me, openLot, 1, overdue: true);
        var staleOpen = TaskGridNotifications.CellsStale(_me, chapter, 1, 48);
        var staleDone = TaskGridNotifications.CellsStale(_me, clearChapter, 1, 48);
        var queueDone = Notification.Create(_me, NotificationType.ReviewQueueStale, "t", "m", chapterId: chapter);
        var otherUpdate = Notification.Create(_me, NotificationType.AssignmentUpdated, "Chương 1 sẵn sàng chốt", "m", chapterId: clearChapter);
        _rows.AddRange([lotDone, lotEscalated, lotOpen, staleOpen, staleDone, queueDone, otherUpdate]);

        var result = await new GetMyNotificationsQueryHandler(_db.Object)
            .Handle(new GetMyNotificationsQuery(_me), CancellationToken.None);

        result.Value!.Items.Where(i => i.IsCompleted).Select(i => i.Id)
            .Should().BeEquivalentTo([lotDone.Id, lotEscalated.Id, staleDone.Id, queueDone.Id]);
    }

    [Fact]
    public async Task List_MarksAssignedTask_Completed_OnlyWhenAllMyCellsInChapterApproved()
    {
        var doneChapter = NewChapter();
        var openChapter = NewChapter();
        var lotDone = StageTaskLot.Create(Guid.NewGuid(), doneChapter, Guid.NewGuid(), _me, WorkspaceRole.Artist, Guid.NewGuid(), null, null);
        var lotOpen = StageTaskLot.Create(Guid.NewGuid(), openChapter, Guid.NewGuid(), _me, WorkspaceRole.Artist, Guid.NewGuid(), null, null);
        StageTask Cell(Guid chapterId, Guid lotId, StageTaskStatus status)
        {
            var t = StageTask.Create(Guid.NewGuid(), chapterId, Guid.NewGuid(), Guid.NewGuid());
            t.AssignTo(lotId, prerequisitesApproved: true);
            t.Start(prerequisitesApproved: true);
            if (status == StageTaskStatus.Approved) t.Submit(null, isApprovalGate: false);
            return t;
        }
        _db.Setup(d => d.StageTaskLots).Returns(DbSetMockHelper.CreateDbSetMock(new List<StageTaskLot> { lotDone, lotOpen }));
        _db.Setup(d => d.StageTasks).Returns(DbSetMockHelper.CreateDbSetMock(new List<StageTask>
        {
            Cell(doneChapter, lotDone.Id, StageTaskStatus.Approved),
            Cell(doneChapter, lotDone.Id, StageTaskStatus.Approved),
            Cell(openChapter, lotOpen.Id, StageTaskStatus.Approved),
            Cell(openChapter, lotOpen.Id, StageTaskStatus.InProgress),
        }));
        var done = Notification.Create(_me, NotificationType.AssignmentAssigned, "xong", "m", chapterId: doneChapter);
        var open = Notification.Create(_me, NotificationType.AssignmentAssigned, "chưa", "m", chapterId: openChapter);
        var info = Notification.Create(_me, NotificationType.AssignmentApproved, "tin", "m", chapterId: doneChapter);
        _rows.AddRange([done, open, info]);

        var result = await new GetMyNotificationsQueryHandler(_db.Object)
            .Handle(new GetMyNotificationsQuery(_me), CancellationToken.None);

        var byId = result.Value!.Items.ToDictionary(i => i.Id, i => i.IsCompleted);
        byId[done.Id].Should().BeTrue();
        byId[open.Id].Should().BeFalse();
        byId[info.Id].Should().BeFalse();
    }
}

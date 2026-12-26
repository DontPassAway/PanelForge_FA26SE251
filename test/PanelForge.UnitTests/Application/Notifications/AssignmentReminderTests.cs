using FluentAssertions;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Notifications;

/// <summary>UC-14: nhắc người nhận lô lưới / yêu cầu sửa sắp đến hạn / quá hạn, một lần cho mỗi hạn, không nhắc việc đã xong hoặc chương đã khoá.</summary>
public class AssignmentReminderTests
{
    private static readonly DateTime Now = new(2026, 10, 7, 9, 0, 0, DateTimeKind.Utc);

    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;
    private readonly Guid _artist = Guid.NewGuid();
    private readonly Guid _assigner = Guid.NewGuid();

    public AssignmentReminderTests()
    {
        var studio = StudioWorkspace.Create("Studio", Guid.NewGuid());
        _series = DomainSeries.Create(studio.Id, "Moon", ReadingDirection.RightToLeft);
        _chapter = Chapter.Create(_series.Id, 1).InProduction();
        _db.StudioWorkspaces.Add(studio);
        _db.Series.Add(_series);
        _db.Chapters.Add(_chapter);
        // Chỉ người còn trong đội ngũ mới được nhắc (UHC-P5)
        _db.WorkspaceMembers.AddRange(WorkspaceMember.Create(studio.Id, _artist, WorkspaceRole.Member),
            WorkspaceMember.Create(studio.Id, _assigner, WorkspaceRole.Member));
        _db.SeriesMembers.AddRange(SeriesMember.Create(_series.Id, _artist, WorkspaceRole.Artist),
            SeriesMember.Create(_series.Id, _assigner, WorkspaceRole.Producer));
        _db.SaveChanges();
    }

    /// <summary>Lô lưới giao cho Artist, một ô đã giao (chưa nộp) với hạn <paramref name="due"/>.</summary>
    private (StageTaskLot Lot, StageTask Cell) Job(DateTime? due, Chapter? chapter = null)
    {
        var c = chapter ?? _chapter;
        var stageId = Guid.NewGuid();
        var lot = StageTaskLot.Create(c.SeriesId, c.Id, stageId, _artist, WorkspaceRole.Artist, _assigner, "Vẽ trang 1", due);
        var cell = StageTask.Create(c.SeriesId, c.Id, stageId, Guid.NewGuid());
        cell.AssignTo(lot.Id, prerequisitesApproved: true);
        _db.AddRange(lot, cell);
        _db.SaveChanges();
        return (lot, cell);
    }

    private Task<int> RunAsync(DateTime? at = null) =>
        AttentionTestScan.Run(_db, at ?? Now);

    [Fact]
    public async Task DueWithinLead_NotifiesAssigneeOnce()
    {
        var (lot, _) = Job(Now.AddHours(5));

        (await RunAsync()).Should().Be(1);
        (await RunAsync()).Should().Be(0, "đã nhắc cho hạn này rồi");

        _db.Notifications.Should().ContainSingle(n =>
            n.UserId == _artist && n.Message.Contains(lot.Id.ToString()) && n.Type == NotificationType.AssignmentDueSoon &&
            n.ChapterId == _chapter.Id);
    }

    [Fact]
    public async Task DueBeyondLead_IsNotRemindedYet()
    {
        Job(Now.AddHours(30));

        (await RunAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Overdue_NotifiesAssigneeAndAssignerOnce_IncludingLongOverdueLots()
    {
        var (recent, _) = Job(Now.AddHours(-3));
        var (old, _) = Job(Now.AddDays(-30));

        (await RunAsync()).Should().Be(5);
        (await RunAsync()).Should().Be(0);

        _db.Notifications.Count(n => n.Message.Contains(old.Id.ToString())).Should().Be(3);
        _db.Notifications.Where(n => n.Message.Contains(recent.Id.ToString())).Should().OnlyContain(n => n.Type == NotificationType.AssignmentOverdue);
        _db.Notifications.Where(n => n.Message.Contains(recent.Id.ToString())).Select(n => n.UserId).Should().BeEquivalentTo([_artist, _assigner]);
    }

    [Fact]
    public async Task LongOverdue_RenotifiesAtInterval()
    {
        var (lot, _) = Job(Now.AddDays(-30));
        (await RunAsync()).Should().Be(3);
        (await RunAsync(Now.AddHours(24).AddTicks(-1))).Should().Be(0);
        (await RunAsync(Now.AddHours(24))).Should().Be(3);
        _db.AttentionItems.Should().ContainSingle(i => i.SubjectId == lot.Id && i.NotifyCount == 2);
    }

    [Fact]
    public async Task DueSoonThenOverdue_AreTwoSeparateReminders()
    {
        Job(Now.AddHours(2));
        await RunAsync();

        (await RunAsync(Now.AddHours(3))).Should().Be(2, "quá hạn báo cả người nhận lẫn người giao");

        _db.Notifications.Where(n => n.UserId == _artist).Select(n => n.Type).ToList().Should()
            .BeEquivalentTo([NotificationType.AssignmentDueSoon, NotificationType.AssignmentOverdue]);
    }

    [Fact]
    public async Task ChangedDueDateWithinLead_HasSameOpenItem()
    {
        var (lot, _) = Job(Now.AddHours(5));
        await RunAsync();

        lot.UpdateDetails(lot.Brief, Now.AddHours(8));
        await _db.SaveChangesAsync();

        (await RunAsync()).Should().Be(0);
        _db.AttentionItems.Should().ContainSingle(i => i.SubjectId == lot.Id && i.NotifyCount == 1);
    }

    [Theory]
    [InlineData(StageTaskStatus.Submitted)]
    [InlineData(StageTaskStatus.UnderReview)]
    [InlineData(StageTaskStatus.Approved)]
    public async Task FinishedOrWaitingForReview_IsNotReminded(StageTaskStatus status)
    {
        var (lot, cell) = Job(Now.AddHours(2));
        (await RunAsync()).Should().Be(1);
        cell.Start(prerequisitesApproved: true);
        cell.Submit(null, isApprovalGate: true);
        if (status >= StageTaskStatus.UnderReview) cell.OpenReview(Guid.NewGuid());
        if (status == StageTaskStatus.Approved) cell.Approve();
        await _db.SaveChangesAsync();

        (await RunAsync()).Should().Be(0);
        _db.AttentionItems.Should().ContainSingle(i => i.Resolution == "auto" && i.ResolvedAt == Now);
        cell.Status.Should().Be(status);
        lot.Status.Should().Be(StageTaskLotStatus.Active);
    }

    [Fact]
    public async Task NoDueDate_OrLockedChapter_IsNotReminded()
    {
        Job(null);
        var approved = Chapter.Create(_series.Id, 2).InProduction();
        _db.Chapters.Add(approved);
        await _db.SaveChangesAsync();
        Job(Now.AddHours(2), approved);
        approved.Approve();
        await _db.SaveChangesAsync();

        (await RunAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ChangeRequest_DueWithinLead_NotifiesResponsibleUserOnce()
    {
        var cr = ChangeRequest.CreateForStageTask(Guid.NewGuid(), _chapter.Id, _artist, Guid.NewGuid(),
            "Vẽ lại mắt nhân vật", dueDate: Now.AddHours(5));
        _db.ChangeRequests.Add(cr);
        await _db.SaveChangesAsync();

        (await RunAsync()).Should().Be(1);
        (await RunAsync()).Should().Be(0, "đã nhắc cho hạn yêu cầu sửa này rồi");

        _db.Notifications.Should().ContainSingle(n =>
            n.UserId == _artist && n.AssignmentId == cr.WorkItemId && n.Type == NotificationType.ChangeRequestDueSoon && n.ChapterId == _chapter.Id);
    }

    [Fact]
    public async Task ChangeRequest_Overdue_NotifiesResponsibleAndEditor_ThenProducer()
    {
        var editor = Guid.NewGuid();
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_series.WorkspaceId, editor, WorkspaceRole.Member));
        _db.SeriesMembers.Add(SeriesMember.Create(_series.Id, editor, WorkspaceRole.Editor));
        var cr = ChangeRequest.CreateForStageTask(Guid.NewGuid(), _chapter.Id, _artist, editor,
            "Chỉnh sửa bubble thoại trang 3", dueDate: Now.AddHours(-4));
        _db.ChangeRequests.Add(cr);
        await _db.SaveChangesAsync();

        (await RunAsync()).Should().Be(2);
        (await RunAsync()).Should().Be(0);

        _db.Notifications.Should().OnlyContain(n => n.Type == NotificationType.ChangeRequestOverdue && n.ChapterId == _chapter.Id);
        _db.Notifications.Select(n => n.UserId).Should().BeEquivalentTo([_artist, editor]);

        (await RunAsync(Now.AddHours(24))).Should().Be(3, "quá hạn thêm 24 giờ thì Producer (chủ Studio) cũng nhận");
    }

    [Fact]
    public async Task ChangeRequest_ResolvedOrVerified_IsNotReminded()
    {
        var cr = ChangeRequest.CreateForStageTask(Guid.NewGuid(), _chapter.Id, _artist, Guid.NewGuid(),
            "Sửa màu nền", dueDate: Now.AddHours(-2));
        cr.Resolve("Đã đổi sang màu xanh");
        _db.ChangeRequests.Add(cr);
        await _db.SaveChangesAsync();

        (await RunAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ManualRun_OnlyRemindsWorkspacesWhereCallerIsProducer()
    {
        Job(Now.AddHours(5));
        var producer = Guid.NewGuid();
        var writer = Guid.NewGuid();
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_series.WorkspaceId, producer, WorkspaceRole.Producer));
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_series.WorkspaceId, writer, WorkspaceRole.Writer));
        await _db.SaveChangesAsync();

        Task<int> RunAs(Guid user) =>
            AttentionTestScan.Run(_db, Now, user);

        (await RunAs(writer)).Should().Be(0, "không phải Producer của workspace này");
        (await RunAs(Guid.NewGuid())).Should().Be(0, "không thuộc workspace");
        (await RunAs(producer)).Should().Be(1);
        (await RunAs(writer)).Should().Be(0);
        _db.AttentionItems.Should().ContainSingle(i => i.ResolvedAt == null);
    }
}

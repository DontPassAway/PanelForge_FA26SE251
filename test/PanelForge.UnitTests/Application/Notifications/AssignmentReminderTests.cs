using FluentAssertions;
using PanelForge.Application.Features.Notifications.Commands.SendAssignmentReminders;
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
    private static readonly TimeSpan Lead = TimeSpan.FromHours(24);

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
        new SendAssignmentRemindersCommandHandler(_db).Handle(new SendAssignmentRemindersCommand(Lead, at ?? Now), default);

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
    public async Task Overdue_NotifiesAssigneeAndAssignerOnce_AndIgnoresVeryOldOnes()
    {
        var (recent, _) = Job(Now.AddHours(-3));
        Job(Now.AddDays(-30));

        (await RunAsync()).Should().Be(2);
        (await RunAsync()).Should().Be(0);

        _db.Notifications.Should().OnlyContain(n => n.Message.Contains(recent.Id.ToString()) && n.Type == NotificationType.AssignmentOverdue);
        _db.Notifications.Select(n => n.UserId).Should().BeEquivalentTo([_artist, _assigner]);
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
    public async Task ChangedDueDate_RemindsAgain()
    {
        var (lot, _) = Job(Now.AddHours(5));
        await RunAsync();

        lot.UpdateDetails(lot.Brief, Now.AddHours(8));
        await _db.SaveChangesAsync();

        (await RunAsync()).Should().Be(1);
    }

    [Theory]
    [InlineData(StageTaskStatus.Submitted)]
    [InlineData(StageTaskStatus.UnderReview)]
    [InlineData(StageTaskStatus.Approved)]
    public async Task FinishedOrWaitingForReview_IsNotReminded(StageTaskStatus status)
    {
        var (_, cell) = Job(Now.AddHours(2));
        cell.Start(prerequisitesApproved: true);
        cell.Submit(null, isApprovalGate: true);
        if (status >= StageTaskStatus.UnderReview) cell.OpenReview(Guid.NewGuid());
        if (status == StageTaskStatus.Approved) cell.Approve();
        await _db.SaveChangesAsync();

        (await RunAsync()).Should().Be(0);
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
    public async Task ChangeRequest_Overdue_NotifiesResponsibleUserOnce()
    {
        var cr = ChangeRequest.CreateForStageTask(Guid.NewGuid(), _chapter.Id, _artist, Guid.NewGuid(),
            "Chỉnh sửa bubble thoại trang 3", dueDate: Now.AddHours(-4));
        _db.ChangeRequests.Add(cr);
        await _db.SaveChangesAsync();

        (await RunAsync()).Should().Be(1);
        (await RunAsync()).Should().Be(0);

        _db.Notifications.Should().ContainSingle(n =>
            n.UserId == _artist && n.AssignmentId == cr.WorkItemId && n.Type == NotificationType.ChangeRequestOverdue && n.ChapterId == _chapter.Id);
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
            new SendAssignmentRemindersCommandHandler(_db).Handle(new SendAssignmentRemindersCommand(Lead, Now, user), default);

        (await RunAs(writer)).Should().Be(0, "không phải Producer của workspace này");
        (await RunAs(Guid.NewGuid())).Should().Be(0, "không thuộc workspace");
        (await RunAs(producer)).Should().Be(1);
    }
}

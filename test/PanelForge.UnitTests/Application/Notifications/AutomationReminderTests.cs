using FluentAssertions;
using PanelForge.Application.Features.TaskGrid.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Notifications;

/// <summary>
/// Assign Automation chung cho mọi Studio (SystemFlowPolicy): R3 nhắc trước hạn 24 giờ, leo thang khi quá hạn 24 giờ,
/// ô bị ngâm; G3 nhắc chốt chương.
/// </summary>
public class AutomationReminderTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly StudioWorkspace _studio;
    private readonly Chapter _chapter;
    private readonly Guid _artist = Guid.NewGuid();
    private readonly Guid _assigner = Guid.NewGuid();
    private readonly Guid _stageId = Guid.NewGuid();

    public AutomationReminderTests()
    {
        _studio = StudioWorkspace.Create("Studio", Guid.NewGuid());
        var series = DomainSeries.Create(_studio.Id, "Moon", ReadingDirection.RightToLeft);
        _chapter = Chapter.Create(series.Id, 1).InProduction();
        _db.AddRange(_studio, series, _chapter);
        // Chỉ người còn trong đội ngũ mới được nhắc (UHC-P5)
        _db.AddRange(WorkspaceMember.Create(_studio.Id, _artist, WorkspaceRole.Member), SeriesMember.Create(series.Id, _artist, WorkspaceRole.Artist),
            WorkspaceMember.Create(_studio.Id, _assigner, WorkspaceRole.Member), SeriesMember.Create(series.Id, _assigner, WorkspaceRole.Editor));
        _db.SaveChanges();
    }

    private (StageTaskLot Lot, StageTask Cell) OpenLot(DateTime? due)
    {
        var lot = StageTaskLot.Create(_chapter.SeriesId, _chapter.Id, _stageId, _artist, WorkspaceRole.Artist, _assigner, null, due);
        var cell = StageTask.Create(_chapter.SeriesId, _chapter.Id, _stageId, Guid.NewGuid());
        cell.AssignTo(lot.Id, prerequisitesApproved: true);
        _db.AddRange(lot, cell);
        _db.SaveChanges();
        return (lot, cell);
    }

    private Task<int> Run(DateTime now) =>
        AttentionTestScan.Run(_db, now);

    [Fact]
    public async Task Reminds24HoursBeforeDue()
    {
        var now = DateTime.UtcNow;
        OpenLot(now.AddHours(30));
        (await Run(now)).Should().Be(0, "còn hơn 24 giờ");

        (await Run(now.AddHours(7))).Should().Be(1);
        _db.Notifications.Should().ContainSingle(n => n.UserId == _artist && n.Type == NotificationType.AssignmentDueSoon);
    }

    [Fact]
    public async Task OverdueBeyond24Hours_AlsoTellsOwner_Once()
    {
        var now = DateTime.UtcNow;
        OpenLot(now.AddHours(-25));

        (await Run(now)).Should().Be(3, "người làm + người giao + Owner");
        (await Run(now)).Should().Be(0);
        _db.Notifications.Should().ContainSingle(n => n.UserId == _studio.OwnerId && n.Title.Contains("24 giờ"));
    }

    [Fact]
    public async Task OverdueWithin24Hours_DoesNotEscalate()
    {
        var now = DateTime.UtcNow;
        OpenLot(now.AddHours(-3));

        await Run(now);
        _db.Notifications.Should().NotContain(n => n.UserId == _studio.OwnerId);
    }

    [Fact]
    public async Task StaleReadyCell_TellsOwner_After24Hours()
    {
        OpenLot(null);

        (await Run(DateTime.UtcNow.AddHours(13))).Should().Be(0, "chưa quá 24 giờ");

        var later = DateTime.UtcNow.AddHours(25);
        (await Run(later)).Should().Be(1);
        (await Run(later)).Should().Be(0, "nội dung cố định nên không báo lặp");
        _db.Notifications.Should().ContainSingle(n => n.UserId == _studio.OwnerId && n.Title.Contains("bị ngâm"));
    }

    [Fact]
    public async Task G3_NudgesOwnerOnce_WhenEveryCellApproved()
    {
        // BR-12: trang phải có ô cấp Trang trong lô Artist/Letterer thì Gate 3 mới tính là đã có việc.
        var page = Page.CreateNew(_chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300);
        var lot = StageTaskLot.Create(_chapter.SeriesId, _chapter.Id, _stageId, _artist, WorkspaceRole.Artist, _assigner, null, null);
        var cell = StageTask.Create(_chapter.SeriesId, _chapter.Id, _stageId, page.Id);
        cell.AssignTo(lot.Id, true);
        _db.AddRange(page, lot, cell);
        _db.SaveChanges();

        await TaskGridAutomation.NudgeChapterLockAsync(_db, _chapter, default);
        _db.Notifications.Should().BeEmpty("còn ô chưa duyệt");

        cell.Start(true);
        cell.Submit(null, isApprovalGate: false);
        _db.SaveChanges();

        await TaskGridAutomation.NudgeChapterLockAsync(_db, _chapter, default);
        await TaskGridAutomation.NudgeChapterLockAsync(_db, _chapter, default);
        _db.Notifications.Should().ContainSingle(n => n.UserId == _studio.OwnerId && n.Title.Contains("sẵn sàng chốt"));
    }

    /// <summary>Quyết định 2026-12-10: duyệt hết trang mà ô duyệt cả chương chưa có người thì báo Producer giao hoặc tự duyệt.</summary>
    [Fact]
    public async Task ChapterReviewOpen_NudgesOwnerToAssignOrReview_Once()
    {
        var pipeline = PipelineDefinition.Create(_studio.Id, "Moon", null, _chapter.SeriesId, false);
        var letter = pipeline.AddStage("Letter", "letter", 1, null, WorkspaceRole.Letterer, isApprovalGate: true, isInitial: true, isTerminal: false);
        var review = pipeline.AddStage("Review", "review", 2, null, WorkspaceRole.Editor, isApprovalGate: true, isInitial: false, isTerminal: false);
        _db.PipelineDefinitions.Add(pipeline);
        _db.Pages.Add(Page.CreateNew(_chapter.Id, 1, LayoutFormat.StandardPage, 1200, 1800, 300));
        var page = StageTask.Create(_chapter.SeriesId, _chapter.Id, letter.Id, Guid.NewGuid());
        var chapterReview = StageTask.Create(_chapter.SeriesId, _chapter.Id, review.Id, null);
        _db.StageTasks.AddRange(page, chapterReview);
        _db.SaveChanges();

        await TaskGridAutomation.NudgeChapterLockAsync(_db, _chapter, default);
        _db.Notifications.Should().BeEmpty("trang chưa qua Final");

        page.AssignTo(Guid.NewGuid(), true);
        page.Start(true);
        page.Submit(null, isApprovalGate: false);
        _db.SaveChanges();

        await TaskGridAutomation.NudgeChapterLockAsync(_db, _chapter, default);
        await TaskGridAutomation.NudgeChapterLockAsync(_db, _chapter, default);
        _db.Notifications.Should().ContainSingle(n => n.UserId == _studio.OwnerId && n.Title.Contains("chờ duyệt cả chương"));
        _db.Notifications.Should().NotContain(n => n.Title.Contains("sẵn sàng chốt"), "ô duyệt cả chương chưa xong");
    }
}

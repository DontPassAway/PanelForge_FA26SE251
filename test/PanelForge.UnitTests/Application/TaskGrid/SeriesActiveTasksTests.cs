using FluentAssertions;
using PanelForge.Application.Common;
using PanelForge.Application.Features.TaskGrid.Queries.GetSeriesActiveTasks;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.TaskGrid;

/// <summary>
/// AG-16: Unit test cho GetSeriesActiveTasksQuery: lấy các ô việc đang hoạt động của series.
/// </summary>
public class SeriesActiveTasksTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly DomainSeries _series;
    private readonly Chapter _chapterInProd;
    private readonly Chapter _chapterPreProd;
    private readonly PipelineDefinition _pipeline;
    private readonly PipelineStage _stagePencil;
    private readonly PipelineStage _stageInk;
    private readonly PipelineStage _stageLettering;
    private readonly Guid _artist = Guid.NewGuid();
    private readonly Guid _editor = Guid.NewGuid();

    public SeriesActiveTasksTests()
    {
        var studio = StudioWorkspace.Create("Studio", Guid.NewGuid());
        _series = DomainSeries.Create(studio.Id, "Moon", ReadingDirection.RightToLeft);

        _pipeline = PipelineDefinition.Create(studio.Id, "Pipeline", seriesId: _series.Id);
        _stagePencil = PipelineStage.Create(_pipeline.Id, "Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist, isInitial: true);
        _stageInk = PipelineStage.Create(_pipeline.Id, "Ink", "ink", 2, allowedRole: WorkspaceRole.Artist, isApprovalGate: true);
        _stageLettering = PipelineStage.Create(_pipeline.Id, "Lettering", "lettering", 3, allowedRole: WorkspaceRole.Letterer);
        _stagePencil.SetTrack("A");
        _stageLettering.SetTrack("B");

        _chapterInProd = Chapter.Create(_series.Id, 1, "Chương 1");
        // Đưa chương 1 sang InProduction
        _chapterInProd.SubmitScript(_artist);
        _chapterInProd.StartProduction(Guid.NewGuid(), "script-hash");

        _chapterPreProd = Chapter.Create(_series.Id, 2, "Chương 2"); // PreProduction

        _db.StudioWorkspaces.Add(studio);
        _db.Series.Add(_series);
        _db.PipelineDefinitions.Add(_pipeline);
        _db.PipelineStages.AddRange(_stagePencil, _stageInk, _stageLettering);
        _db.Chapters.AddRange(_chapterInProd, _chapterPreProd);
        _db.SaveChanges();
    }

    [Fact]
    public async Task SeriesActiveTasks_FiltersAndCalculatesActiveTasksCorrectly()
    {
        // 1. Task 1: InProgress trễ hạn (thuộc InProduction, Pencil, trang 1)
        var page1 = Page.CreateNew(_chapterInProd.Id, 1, default, 1200, 1800, 300);
        _db.Pages.Add(page1);

        var lotOverdue = StageTaskLot.Create(
            _series.Id, _chapterInProd.Id, _stagePencil.Id, _artist, WorkspaceRole.Artist,
            _editor, "Vẽ chì p1", DateTime.UtcNow.AddDays(-2));
        _db.StageTaskLots.Add(lotOverdue);

        var taskInProgressOverdue = StageTask.Create(_series.Id, _chapterInProd.Id, _stagePencil.Id, page1.Id);
        taskInProgressOverdue.AssignTo(lotOverdue.Id, prerequisitesApproved: true);
        taskInProgressOverdue.Start(prerequisitesApproved: true);
        _db.StageTasks.Add(taskInProgressOverdue);

        // 2. Task 2: UnderReview có CR (thuộc InProduction, Ink, trang 1)
        var lotReview = StageTaskLot.Create(
            _series.Id, _chapterInProd.Id, _stageInk.Id, _artist, WorkspaceRole.Artist,
            _editor, "Đi mực p1", DateTime.UtcNow.AddDays(-1));
        _db.StageTaskLots.Add(lotReview);

        var taskUnderReviewWithCr = StageTask.Create(_series.Id, _chapterInProd.Id, _stageInk.Id, page1.Id);
        taskUnderReviewWithCr.AssignTo(lotReview.Id, prerequisitesApproved: true);
        taskUnderReviewWithCr.Start(prerequisitesApproved: true);
        var sub = StageTaskSubmission.Create(taskUnderReviewWithCr.Id, _chapterInProd.Id, _artist, 1, [], autoApproved: false);
        _db.StageTaskSubmissions.Add(sub);
        taskUnderReviewWithCr.Submit(sub.Id, isApprovalGate: true);
        taskUnderReviewWithCr.OpenReview(_editor);
        _db.StageTasks.Add(taskUnderReviewWithCr);

        var reworkDue = DateTime.UtcNow.AddDays(2);
        var openCr = ChangeRequest.CreateForStageTask(taskUnderReviewWithCr.Id, _chapterInProd.Id, _artist, _editor, "Nét mực nhạt", dueDate: reworkDue);
        _db.ChangeRequests.Add(openCr);

        // 3. Task 3: Assigned nhưng chưa đủ tiền đề (ReadyAt == null) -> KHÔNG được hiện
        var taskAssignedNotReady = StageTask.Create(_series.Id, _chapterInProd.Id, _stageInk.Id, page1.Id);
        taskAssignedNotReady.AssignTo(lotReview.Id, prerequisitesApproved: false); // ReadyAt = null
        _db.StageTasks.Add(taskAssignedNotReady);

        // 4. Task 4: Thuộc chương PreProduction -> KHÔNG được hiện
        var taskInPreProd = StageTask.Create(_series.Id, _chapterPreProd.Id, _stagePencil.Id, null);
        taskInPreProd.AssignTo(lotOverdue.Id, prerequisitesApproved: true);
        taskInPreProd.Start(prerequisitesApproved: true);
        _db.StageTasks.Add(taskInPreProd);

        await _db.SaveChangesAsync();

        var handler = new GetSeriesActiveTasksQueryHandler(_db);
        var result = await handler.Handle(new GetSeriesActiveTasksQuery(_series.Id), default);

        result.IsSuccess.Should().BeTrue();
        var tasks = result.Value!;
        tasks.Should().HaveCount(2, "Task chưa đủ tiền đề và task thuộc chương PreProduction không được hiện");

        // Kiểm tra task 1: InProgress trễ hạn
        var t1 = tasks.First(t => t.TaskId == taskInProgressOverdue.Id);
        t1.Status.Should().Be(StageTaskStatus.InProgress);
        t1.IsOverdue.Should().BeTrue("ô đang làm trễ hạn thì isOverdue phải true");
        t1.DueDate.Should().NotBeNull();
        t1.PageNumber.Should().Be(1);
        t1.AwaitingStageName.Should().BeNull("ô InProgress có nhánh anh em chưa nộp thì AwaitingStageName == null");

        // Kiểm tra task 2: UnderReview có CR
        var t2 = tasks.First(t => t.TaskId == taskUnderReviewWithCr.Id);
        t2.Status.Should().Be(StageTaskStatus.UnderReview);
        t2.IsOverdue.Should().BeFalse("ô đang duyệt không tính trễ hạn vào tay người làm");
        t2.OpenChangeRequests.Should().Be(1, "phải đếm được 1 CR Open của StageTaskId");
        t2.ReworkDueDate.Should().Be(reworkDue, "ASG-12: thẻ hiện hạn sửa của yêu cầu còn mở");
        t2.ReviewerUserId.Should().Be(_editor);
    }

    [Fact]
    public async Task SeriesActiveTasks_IncludeApproved_AddsApprovedTasksOnlyWhenAsked()
    {
        var page1 = Page.CreateNew(_chapterInProd.Id, 1, default, 1200, 1800, 300);
        _db.Pages.Add(page1);
        var lot = StageTaskLot.Create(
            _series.Id, _chapterInProd.Id, _stagePencil.Id, _artist, WorkspaceRole.Artist,
            _editor, "Vẽ chì p1", DateTime.UtcNow.AddDays(3));
        _db.StageTaskLots.Add(lot);

        var approved = StageTask.Create(_series.Id, _chapterInProd.Id, _stagePencil.Id, page1.Id);
        approved.AssignTo(lot.Id, prerequisitesApproved: true);
        approved.Start(prerequisitesApproved: true);
        approved.Submit(null, isApprovalGate: true);
        approved.OpenReview(_editor);
        approved.Approve();
        _db.StageTasks.Add(approved);

        var approvedPreProd = StageTask.Create(_series.Id, _chapterPreProd.Id, _stagePencil.Id, null);
        approvedPreProd.AssignTo(lot.Id, prerequisitesApproved: true);
        approvedPreProd.Start(prerequisitesApproved: true);
        approvedPreProd.Submit(null, isApprovalGate: false);
        _db.StageTasks.Add(approvedPreProd);
        await _db.SaveChangesAsync();

        var handler = new GetSeriesActiveTasksQueryHandler(_db);
        var withoutApproved = await handler.Handle(new GetSeriesActiveTasksQuery(_series.Id), default);
        var withApproved = await handler.Handle(new GetSeriesActiveTasksQuery(_series.Id, IncludeApproved: true), default);

        approved.Status.Should().Be(StageTaskStatus.Approved);
        withoutApproved.Value!.Should().NotContain(t => t.TaskId == approved.Id, "mặc định giữ nguyên hành vi cũ");
        withApproved.Value!.Should().ContainSingle(t => t.Status == StageTaskStatus.Approved)
            .Which.TaskId.Should().Be(approved.Id, "chỉ lấy ô đã duyệt của chương InProduction");
    }

    [Fact]
    public async Task SeriesActiveTasks_SeriesNotFound_ReturnsNotFound()
    {
        var nonExistentId = Guid.NewGuid();
        var handler = new GetSeriesActiveTasksQueryHandler(_db);
        var result = await handler.Handle(new GetSeriesActiveTasksQuery(nonExistentId), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }
}

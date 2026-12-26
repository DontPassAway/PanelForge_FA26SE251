using System.Data;
using System.Data.Common;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Admin.Commands.DeactivateUser;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.MemberWork.Commands.ReassignMemberWork;
using PanelForge.Application.Features.MemberWork.Models;
using PanelForge.Application.Features.MemberWork.Queries.GetMemberOpenWork;
using PanelForge.Application.Features.MemberWork.Queries.GetUnassignedMemberWork;
using PanelForge.Application.Features.SeriesMembers.Commands.RemoveSeriesMember;
using PanelForge.Application.Features.SeriesMembers.Commands.UpdateSeriesMemberRole;
using PanelForge.Application.Features.TaskGrid.Commands.AssignStageTaskLots;
using PanelForge.Application.Features.TaskGrid.Commands.RequestStageTaskChanges;
using PanelForge.Application.Features.TaskGrid.Models;
using PanelForge.Application.Features.TaskGrid.Queries.GetReworkCandidates;
using PanelForge.Application.Features.Workspaces.Commands.RemoveMember;
using PanelForge.Application.Features.Workspaces.Commands.UpdateMemberRole;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Application.Notifications;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.MemberWork;

/// <summary>UHC-07, UHC-08, UHC-P1..P8: việc của người rời Studio hoặc Series không bị bỏ quên và không gắn lại cho họ.</summary>
public class MemberWorkTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly User _owner = User.Create("owner@test.com", "Owner");
    private readonly User _producer = User.Create("producer@test.com", "Producer");
    private readonly User _leaver = User.Create("leaver@test.com", "Minh Anh");
    private readonly User _artist = User.Create("artist@test.com", "Artist B");
    private readonly User _editor = User.Create("editor@test.com", "Editor");
    private readonly User _translator = User.Create("translator@test.com", "Translator");
    private readonly User _letterer = User.Create("letterer@test.com", "Letterer");
    private readonly StudioWorkspace _studio;
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;
    private readonly PipelineStage _pencil, _ink;
    private readonly List<Page> _pages;
    private readonly List<Panel> _panels;
    private readonly RecordingUnitOfWork _uow = new();

    /// <summary>InMemory không rollback thật: ghi lại rằng operation đã ném, tức transaction PostgreSQL sẽ rollback.</summary>
    private sealed class RecordingUnitOfWork : IUnitOfWork
    {
        public bool RolledBack { get; private set; }

        public async Task<TResult> ExecuteInTransactionAsync<TResult>(
            Func<CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken = default)
        {
            try { return await operation(cancellationToken); }
            catch { RolledBack = true; throw; }
        }
    }

    public MemberWorkTests()
    {
        _studio = StudioWorkspace.Create("Studio", _owner.Id);
        _series = DomainSeries.Create(_studio.Id, "Moon", ReadingDirection.RightToLeft);
        _chapter = Chapter.Create(_series.Id, 1).InProduction();
        var pipeline = PipelineDefinition.Create(_studio.Id, "Pipeline", seriesId: _series.Id);
        _pencil = PipelineStage.Create(pipeline.Id, "Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist, isInitial: true);
        _ink = PipelineStage.Create(pipeline.Id, "Ink", "ink", 2, allowedRole: WorkspaceRole.Artist, isApprovalGate: true);
        _pages = Enumerable.Range(1, 3).Select(n => Page.CreateNew(_chapter.Id, n, default, 1200, 1800, 300)).ToList();
        _panels = _pages.Select(p => Panel.Create(p.Id, 1, 1, "{\"x\":0,\"y\":0,\"width\":10,\"height\":10}")).ToList();

        _db.AddRange(_owner, _producer, _leaver, _artist, _editor, _translator, _letterer, _studio, _series, _chapter, pipeline, _pencil, _ink);
        _db.AddRange(_pages);
        _db.AddRange(_panels);
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_studio.Id, _producer.Id, WorkspaceRole.Producer));
        Join(_leaver, WorkspaceRole.Artist);
        Join(_artist, WorkspaceRole.Artist);
        Join(_editor, WorkspaceRole.Editor);
        Join(_translator, WorkspaceRole.Letterer);
        Join(_letterer, WorkspaceRole.Letterer);
        _db.SaveChanges();
    }

    private void Join(User user, WorkspaceRole role)
    {
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_studio.Id, user.Id, WorkspaceRole.Member));
        _db.SeriesMembers.Add(SeriesMember.Create(_series.Id, user.Id, role));
    }

    private StageTask Cell(PipelineStage stage, int page, User holder, StageTaskStatus status = StageTaskStatus.InProgress, User? reviewer = null)
    {
        var lot = StageTaskLot.Create(_series.Id, _chapter.Id, stage.Id, holder.Id, WorkspaceRole.Artist, _producer.Id, "Brief", null);
        var cell = StageTask.Create(_series.Id, _chapter.Id, stage.Id, _pages[page - 1].Id);
        cell.AssignTo(lot.Id);
        cell.Start(prerequisitesApproved: true);
        if (status is StageTaskStatus.Submitted or StageTaskStatus.UnderReview) cell.Submit(null, isApprovalGate: true);
        if (status == StageTaskStatus.UnderReview) cell.OpenReview(reviewer!.Id);
        _db.AddRange(lot, cell);
        _db.SaveChanges();
        return cell;
    }

    private ChangeRequest Request(StageTask cell, User responsible, DateTime? due = null)
    {
        var request = ChangeRequest.CreateForStageTask(cell.Id, _chapter.Id, responsible.Id, _editor.Id, "Sửa tay nhân vật", dueDate: due);
        _db.ChangeRequests.Add(request);
        _db.SaveChanges();
        return request;
    }

    private (ChapterEdition Edition, PageTranslationReview Page) Edition(User translator)
    {
        var edition = ChapterEdition.Create(_chapter.Id, "en", EditionStatus.Draft);
        edition.Open(translator.Id, null, _producer.Id);
        var page = PageTranslationReview.Create(edition.Id, _chapter.Id, _pages[0].Id, "en");
        page.AssignTranslator(translator.Id);
        page.Submit(translator.Id);
        edition.SubmitTranslation(translator.Id);
        _db.AddRange(edition, page);
        _db.SaveChanges();
        return (edition, page);
    }

    private BibleEntry Design(User artist)
    {
        var bible = SeriesBible.Create(_series.Id, _studio.Id, "Bible");
        var entry = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "Goku", "Main");
        entry.SetDesignAssignee(artist.Id, new DateOnly(2027, 1, 5), _editor.Id);
        _db.AddRange(bible, entry);
        _db.SaveChanges();
        return entry;
    }

    private WorkspaceAuthorizationService Auth => new(_db);

    private Task<Result<MemberWorkResultDto>> RemoveFromStudio(User user, params MemberWorkReassignment[] reassignments) =>
        new RemoveWorkspaceMemberCommandHandler(_db, Auth, _uow)
            .Handle(new RemoveWorkspaceMemberCommand(_producer.Id, _studio.Id, user.Id, reassignments), default);

    private Task<Result<MemberWorkResultDto>> RemoveFromSeries(User user, params MemberWorkReassignment[] reassignments) =>
        new RemoveSeriesMemberCommandHandler(_db, Auth, _uow)
            .Handle(new RemoveSeriesMemberCommand(_producer.Id, _series.Id, user.Id, reassignments), default);

    private async Task<MemberOpenWorkDto> OpenWork(User user) =>
        (await new GetMemberOpenWorkQueryHandler(_db, Auth).Handle(new GetMemberOpenWorkQuery(_producer.Id, _studio.Id, user.Id), default)).Value!;

    private List<Notification> Sent(NotificationType type) => _db.Notifications.AsNoTracking().Where(n => n.Type == type).ToList();

    [Fact]
    public async Task OpenWork_ListsFourGroups_SubmittedCellNotReassignable_ProducerOnly()
    {
        var working = Cell(_pencil, 1, _leaver);
        Cell(_pencil, 2, _leaver, StageTaskStatus.Submitted);
        Request(working, _leaver);
        Edition(_leaver);
        Design(_leaver);
        Cell(_pencil, 3, _artist);

        var work = await OpenWork(_leaver);

        work.HasLeft.Should().BeFalse();
        work.Counts.Should().Be(new MemberWorkCountsDto(2, 1, 1, 1, 1));
        work.StageTasks.Select(t => (t.PageNumber, t.CanReassign)).Should().Equal((1, true), (2, false));
        work.StageTasks[0].ReceiverRoles.Should().Equal(WorkspaceRole.Artist);
        work.Translations.Select(t => t.ItemType).Should().BeEquivalentTo([MemberWorkItemType.Edition, MemberWorkItemType.TranslationPage]);
        work.BibleDesigns.Single().Name.Should().Be("Goku");

        var denied = await new GetMemberOpenWorkQueryHandler(_db, Auth)
            .Handle(new GetMemberOpenWorkQuery(_editor.Id, _studio.Id, _leaver.Id), default);
        denied.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task RemoveFromSeries_WithOpenWork_IsNotBlocked_AndReportsOnceWithCount()
    {
        var working = Cell(_pencil, 1, _leaver);
        var submitted = Cell(_pencil, 2, _leaver, StageTaskStatus.Submitted);
        Request(working, _leaver);

        var result = await RemoveFromSeries(_leaver);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Should().Be(new MemberWorkResultDto(0, 2));
        working.Status.Should().Be(StageTaskStatus.Unassigned);
        submitted.Status.Should().Be(StageTaskStatus.Submitted);
        var notes = Sent(NotificationType.MemberWorkUnassigned);
        notes.Select(n => n.UserId).Should().BeEquivalentTo([_owner.Id, _producer.Id]);
        notes[0].Message.Should().Contain("Minh Anh").And.Contain("1 ô việc · 1 phiếu sửa");
        _db.AuditLogs.Should().ContainSingle(a => a.Action == "MEMBER_WORK_RELEASED" && a.UserId == _producer.Id);

        var left = await OpenWork(_leaver);
        left.HasLeft.Should().BeTrue();
        left.StageTasks.Should().Contain(t => t.ItemId == working.Id && t.CanReassign);
        var card = await new GetUnassignedMemberWorkQueryHandler(_db, Auth).Handle(new GetUnassignedMemberWorkQuery(_producer.Id, _studio.Id), default);
        card.Value!.Single().Counts.Should().Be(new MemberWorkCountsDto(1, 1, 0, 0, 0), "ô đã nộp vẫn chờ Editor, không phải việc chưa giao");
    }

    [Fact]
    public async Task RemoveEditorFromSeries_ReturnsReviewLocks_AndNotifiesProducers()
    {
        var cell = Cell(_ink, 1, _artist, StageTaskStatus.UnderReview, _editor);

        (await RemoveFromSeries(_editor)).IsSuccess.Should().BeTrue();

        cell.Status.Should().Be(StageTaskStatus.Submitted);
        cell.ReviewerUserId.Should().BeNull();
        Sent(NotificationType.MemberWorkUnassigned).Should().HaveCount(2).And.OnlyContain(n => n.Message.Contains("1 ô đang duyệt"));
    }

    [Fact]
    public async Task EditorRoleChange_ReturnsReviewLocks_AndNotifiesProducers()
    {
        var cell = Cell(_ink, 1, _artist, StageTaskStatus.UnderReview, _editor);

        var result = await new UpdateSeriesMemberRoleCommandHandler(_db, Auth)
            .Handle(new UpdateSeriesMemberRoleCommand(_producer.Id, _series.Id, _editor.Id, WorkspaceRole.Writer), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        cell.Status.Should().Be(StageTaskStatus.Submitted);
        Sent(NotificationType.ReviewLockReleased).Select(n => n.UserId).Should().BeEquivalentTo([_owner.Id, _producer.Id]);
    }

    [Fact]
    public async Task RemoveFromStudio_WithReassignments_MovesEveryKindOfWork()
    {
        var first = Cell(_pencil, 1, _leaver);
        var second = Cell(_pencil, 2, _leaver);
        var followsCell = Request(first, _leaver);
        var ownRequest = Request(Cell(_pencil, 3, _leaver, StageTaskStatus.Submitted), _leaver);
        var entry = Design(_leaver);
        var (edition, page) = Edition(_leaver);

        var result = await RemoveFromStudio(_leaver,
            new(MemberWorkItemType.StageTask, first.Id, _artist.Id),
            new(MemberWorkItemType.ChangeRequest, ownRequest.Id, _artist.Id),
            new(MemberWorkItemType.Edition, edition.Id, _letterer.Id),
            new(MemberWorkItemType.BibleEntry, entry.Id, _artist.Id));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Should().Be(new MemberWorkResultDto(4, 1), "chỉ ô trang 2 chưa có người nhận");
        _db.StageTaskLots.Single(l => l.Id == first.LotId).AssigneeUserId.Should().Be(_artist.Id);
        second.Status.Should().Be(StageTaskStatus.Unassigned);
        followsCell.ResponsibleUserId.Should().Be(_artist.Id, "phiếu đang mở đi theo ô");
        ownRequest.ResponsibleUserId.Should().Be(_artist.Id);
        edition.AssigneeUserId.Should().Be(_letterer.Id);
        page.AssigneeUserId.Should().Be(_letterer.Id);
        page.Status.Should().Be(PageTranslationStatus.Submitted);
        page.SubmittedByUserId.Should().Be(_leaver.Id);
        entry.AssignedArtistUserId.Should().Be(_artist.Id);
        entry.AssignmentDueDate.Should().Be(new DateOnly(2027, 1, 5));
        _db.AuditLogs.Select(a => a.Action).Should().Contain(
            ["MEMBER_WORK_REASSIGNED", "MEMBER_WORK_RELEASED", "REASSIGN_DEPARTED_TRANSLATOR", "BIBLE_DESIGN_ASSIGNED", "HANDOVER_STAGE_TASKS"]);
        _db.Notifications.Should().NotContain(n => n.UserId == _leaver.Id);
    }

    [Theory]
    [InlineData("wrongRole")]
    [InlineData("notMember")]
    [InlineData("otherHolder")]
    [InlineData("submitted")]
    [InlineData("duplicate")]
    public async Task RemoveFromStudio_BadReassignment_RollsBackEverything(string problem)
    {
        var good = Cell(_pencil, 1, _leaver);
        var bad = problem switch
        {
            "otherHolder" => Cell(_pencil, 2, _artist),
            "submitted" => Cell(_pencil, 2, _leaver, StageTaskStatus.Submitted),
            "duplicate" => good,
            _ => Cell(_pencil, 2, _leaver)
        };
        var receiver = problem switch { "wrongRole" => _letterer.Id, "notMember" => Guid.NewGuid(), _ => _artist.Id };

        var result = await RemoveFromStudio(_leaver,
            new(MemberWorkItemType.StageTask, good.Id, _artist.Id), new(MemberWorkItemType.StageTask, bad.Id, receiver));

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(problem == "duplicate" ? ResultErrorCodes.Validation : ResultErrorCodes.Conflict);
        _uow.RolledBack.Should().BeTrue();
        _db.Notifications.Should().BeEmpty();
        _db.AuditLogs.Should().NotContain(a => a.Action.StartsWith("MEMBER_WORK"));
        _db.StageTaskLots.AsNoTracking().Where(l => l.AssigneeUserId == _artist.Id && l.PipelineStageId == _pencil.Id)
            .Should().HaveCount(problem == "otherHolder" ? 1 : 0);
    }

    [Fact]
    public async Task SelfLeave_CannotReassign()
    {
        var cell = Cell(_pencil, 1, _leaver);

        var result = await new RemoveWorkspaceMemberCommandHandler(_db, Auth, _uow).Handle(new RemoveWorkspaceMemberCommand(
            _leaver.Id, _studio.Id, _leaver.Id, [new(MemberWorkItemType.StageTask, cell.Id, _artist.Id)]), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task ReassignAfterRemoval_GivesReleasedCellAndItsRequestToNewHolder_OnlyForDepartedPerson()
    {
        var cell = Cell(_pencil, 1, _leaver);
        var request = Request(cell, _leaver);
        var handler = new ReassignMemberWorkCommandHandler(_db, Auth, _uow);
        var command = new ReassignMemberWorkCommand(_producer.Id, _studio.Id, _leaver.Id, [new(MemberWorkItemType.StageTask, cell.Id, _artist.Id)]);

        (await handler.Handle(command, default)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "người này vẫn trong đội ngũ");
        (await RemoveFromStudio(_leaver)).IsSuccess.Should().BeTrue();
        var result = await handler.Handle(command, default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value.Should().Be(new MemberWorkResultDto(1, 0));
        cell.Status.Should().Be(StageTaskStatus.Assigned);
        request.ResponsibleUserId.Should().Be(_artist.Id);
    }

    [Fact]
    public async Task DeactivateUser_ReleasesWorkInEveryStudio_AndNotifiesOnce()
    {
        var cell = Cell(_pencil, 1, _leaver);
        var request = Request(cell, _leaver);
        var handler = new DeactivateUserCommandHandler(_db);
        var adminId = Guid.NewGuid();

        (await handler.Handle(new DeactivateUserCommand(_leaver.Id, adminId), default)).IsSuccess.Should().BeTrue();
        (await handler.Handle(new DeactivateUserCommand(_leaver.Id, adminId), default)).IsSuccess.Should().BeTrue();

        cell.Status.Should().Be(StageTaskStatus.Unassigned);
        Sent(NotificationType.MemberWorkUnassigned).Select(n => n.UserId).Should().BeEquivalentTo([_owner.Id, _producer.Id]);
        _db.AuditLogs.Should().ContainSingle(a => a.Action == "MEMBER_WORK_RELEASED" && a.UserId == adminId);
        (await OpenWork(_leaver)).ChangeRequests.Single().ItemId.Should().Be(request.Id);
    }

    [Fact]
    public async Task Detectors_OrphanWorkGoesToProducers_NonMemberNeverReminded()
    {
        var now = DateTime.UtcNow;
        var cell = Cell(_pencil, 1, _leaver);
        Request(cell, _leaver, now.AddHours(-1));
        Edition(_leaver);
        Design(_leaver);
        var lot = StageTaskLot.Create(_series.Id, _chapter.Id, _pencil.Id, _leaver.Id, WorkspaceRole.Artist, _leaver.Id, null, now.AddHours(-1));
        var late = StageTask.Create(_series.Id, _chapter.Id, _pencil.Id, _pages[1].Id);
        late.AssignTo(lot.Id, prerequisitesApproved: true);
        _db.AddRange(lot, late);
        // Dữ liệu cũ: người đã rời trước khi có bước trả việc
        _db.WorkspaceMembers.Remove(_db.WorkspaceMembers.Single(m => m.UserId == _leaver.Id));
        await _db.SaveChangesAsync();

        await AttentionTestScan.Run(_db, now);
        await AttentionTestScan.Run(_db, now.AddMinutes(15));

        _db.Notifications.Should().NotContain(n => n.UserId == _leaver.Id);
        var notes = Sent(NotificationType.MemberWorkUnassigned);
        notes.Select(n => n.UserId).Should().BeEquivalentTo([_owner.Id, _producer.Id], "một thông báo gộp cho mỗi người rời");
        notes[0].Message.Should().Contain("1 phiếu sửa · 1 ấn bản dịch · 1 trang dịch · 1 thiết kế Bible");
        _db.AttentionItems.Count(i => i.Kind == AttentionKind.OrphanWork && i.ResolvedAt == null).Should().Be(4);
    }

    [Fact]
    public async Task OrphanWork_AfterRemovalReport_WaitsForNextReminderCycle()
    {
        Request(Cell(_pencil, 1, _leaver), _leaver);
        (await RemoveFromStudio(_leaver)).IsSuccess.Should().BeTrue();

        await AttentionTestScan.Run(_db, DateTime.UtcNow);
        Sent(NotificationType.MemberWorkUnassigned).Should().HaveCount(2, "Producer vừa được báo lúc gỡ");
        await AttentionTestScan.Run(_db, DateTime.UtcNow.AddHours(25));
        Sent(NotificationType.MemberWorkUnassigned).Should().HaveCount(4);
    }

    [Fact]
    public async Task ReassignDepartedTranslator_OnlyWhenOldTranslatorLeft()
    {
        var (edition, page) = Edition(_translator);
        var handler = new ReassignDepartedTranslatorCommandHandler(_db);
        var command = new ReassignDepartedTranslatorCommand(_chapter.Id, "en", _letterer.Id, _producer.Id);

        (await handler.Handle(command, default)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await RemoveFromStudio(_translator)).IsSuccess.Should().BeTrue();
        (await handler.Handle(command with { UserId = _editor.Id }, default)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await handler.Handle(command with { AssigneeUserId = _artist.Id }, default)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        var result = await handler.Handle(command, default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        edition.AssigneeUserId.Should().Be(_letterer.Id);
        edition.Status.Should().Be(EditionStatus.InReview);
        page.AssigneeUserId.Should().Be(_letterer.Id);
        page.Status.Should().Be(PageTranslationStatus.Submitted);
        _db.AuditLogs.Should().ContainSingle(a => a.Action == "REASSIGN_DEPARTED_TRANSLATOR");
    }

    [Theory]
    [InlineData("cell")]
    [InlineData("request")]
    [InlineData("edition")]
    [InlineData("bible")]
    public async Task ProducerDemotion_WithAnyOpenWork_IsBlocked(string kind)
    {
        switch (kind)
        {
            case "cell": Cell(_pencil, 1, _producer); break;
            case "request": Request(Cell(_pencil, 1, _artist), _producer); break;
            case "edition": Edition(_producer); break;
            default: Design(_producer); break;
        }

        var result = await new UpdateMemberRoleCommandHandler(_db, Auth)
            .Handle(new UpdateMemberRoleCommand(_owner.Id, _studio.Id, _producer.Id, WorkspaceRole.Member), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _db.WorkspaceMembers.Single(m => m.UserId == _producer.Id).Role.Should().Be(WorkspaceRole.Producer);
    }

    private Task<Result<StageTaskDto>> Return(StageTask cell, Guid? reassignTo = null, bool leave = false) =>
        new RequestStageTaskChangesCommandHandler(_db, Mock.Of<IPageRepository>()).Handle(new RequestStageTaskChangesCommand(
            _chapter.Id, cell.Id, _editor.Id, [new(_panels[0].Id, ChangeRequestLayer.Artwork, "Sửa tay")],
            ReassignToUserId: reassignTo, LeaveForProducer: leave), default);

    private async Task<StageTask> SubmittedByDeparted()
    {
        var cell = Cell(_ink, 1, _leaver, StageTaskStatus.Submitted);
        (await RemoveFromStudio(_leaver)).IsSuccess.Should().BeTrue();
        return cell;
    }

    [Fact]
    public async Task ReturnForChanges_SubmitterLeft_ReassignsInSameCommand()
    {
        var cell = await SubmittedByDeparted();

        var result = await Return(cell, _artist.Id);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.AssigneeUserId.Should().Be(_artist.Id);
        cell.Status.Should().Be(StageTaskStatus.ReworkRequired);
        cell.FlaggedPanelIds.Should().Equal(_panels[0].Id);
        _db.StageTaskLots.Single(l => l.Id == cell.LotId).AssigneeUserId.Should().Be(_artist.Id);
        _db.ChangeRequests.Single().ResponsibleUserId.Should().Be(_artist.Id);
        _db.Notifications.Should().NotContain(n => n.UserId == _leaver.Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // không chọn gì thì cũng để Producer giao, không bao giờ gắn lại cho người đã rời
    public async Task ReturnForChanges_SubmitterLeft_LeaveForProducer_ThenAssignCarriesRequest(bool explicitChoice)
    {
        var cell = await SubmittedByDeparted();

        var result = await Return(cell, leave: explicitChoice);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.AssigneeUserId.Should().BeNull();
        cell.Status.Should().Be(StageTaskStatus.ReworkRequired);
        cell.LotId.Should().BeNull();
        var request = _db.ChangeRequests.Single();
        request.ResponsibleUserId.Should().Be(Guid.Empty);
        Sent(NotificationType.ReworkNeedsAssignee).Select(n => n.UserId).Should().BeEquivalentTo([_owner.Id, _producer.Id]);
        (await OpenWork(_leaver)).StageTasks.Single().ItemId.Should().Be(cell.Id);

        var assigned = await new AssignStageTaskLotsCommandHandler(_db).Handle(new AssignStageTaskLotsCommand(
            _chapter.Id, _producer.Id, [new StageTaskLotRequest(_ink.Id, _artist.Id, [cell.Id])], DryRun: false), default);

        assigned.IsSuccess.Should().BeTrue(assigned.ErrorMessage);
        cell.Status.Should().Be(StageTaskStatus.ReworkRequired);
        cell.FlaggedPanelIds.Should().Equal(_panels[0].Id);
        request.ResponsibleUserId.Should().Be(_artist.Id);
    }

    [Fact]
    public async Task ReturnForChanges_InvalidChoices_AreRejectedWithoutChanges()
    {
        var cell = await SubmittedByDeparted();
        var active = Cell(_ink, 2, _artist, StageTaskStatus.Submitted);

        (await Return(cell, _artist.Id, leave: true)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await Return(cell, _editor.Id)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await Return(cell, _leaver.Id)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await Return(cell, _letterer.Id)).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "sai vai trò");
        var notNeeded = await new RequestStageTaskChangesCommandHandler(_db, Mock.Of<IPageRepository>()).Handle(new RequestStageTaskChangesCommand(
            _chapter.Id, active.Id, _editor.Id, [new(_panels[1].Id, ChangeRequestLayer.Artwork, "Sửa")], LeaveForProducer: true), default);
        notNeeded.ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        cell.Status.Should().Be(StageTaskStatus.Submitted);
        active.Status.Should().Be(StageTaskStatus.Submitted);
        _db.ChangeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task ReworkCandidates_PreviousStageFirst_ThenNeighborPage_ExcludesReviewerAndDeparted()
    {
        var neighbor = User.Create("neighbor@test.com", "Artist C");
        _db.Users.Add(neighbor);
        Join(neighbor, WorkspaceRole.Artist);
        await _db.SaveChangesAsync();
        Cell(_pencil, 1, _artist);
        Cell(_ink, 2, neighbor);
        Cell(_ink, 3, _artist);
        var cell = await SubmittedByDeparted();

        var result = (await new GetReworkCandidatesQueryHandler(_db)
            .Handle(new GetReworkCandidatesQuery(_chapter.Id, cell.Id, _editor.Id, ChangeRequestLayer.Artwork), default)).Value!;

        result.HolderLeft.Should().BeTrue();
        result.HolderName.Should().Be("Minh Anh");
        result.Suggestions.Select(s => (s.UserId, s.Reason)).Should().Equal(
            (_artist.Id, ReworkSuggestionReason.PreviousStage), (neighbor.Id, ReworkSuggestionReason.NeighborPage));
        result.Receivers.Select(r => r.UserId).Should().BeEquivalentTo([_artist.Id, neighbor.Id]);
    }

    /// <summary>InMemory chạy cả truy vấn PostgreSQL không dịch được, nên dịch thử sang SQL của Npgsql (không cần kết nối).</summary>
    [Fact]
    public async Task OpenWorkQueries_TranslateToPostgres()
    {
        var interceptor = new SqlOnlyInterceptor();
        await using var db = new PanelForgeDbContext(new DbContextOptionsBuilder<PanelForgeDbContext>()
            .UseNpgsql("Host=localhost").AddInterceptors(interceptor).Options, null);

        await AssignmentRules.OpenWorkCountAsync(db, _leaver.Id, [_series.Id], default);

        interceptor.Commands.Should().HaveCount(6);
    }

    /// <summary>Không mở kết nối; ghi lại câu SQL và trả kết quả rỗng.</summary>
    private sealed class SqlOnlyInterceptor : DbCommandInterceptor, IDbConnectionInterceptor
    {
        public List<string> Commands { get; } = [];

        public ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            new(InterceptionResult.Suppress());

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return new(InterceptionResult<DbDataReader>.SuppressWithResult(new DataTable().CreateDataReader()));
        }
    }
}

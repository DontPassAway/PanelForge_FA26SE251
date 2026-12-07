using PanelForge.Application.Common.Interfaces.Services;
using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Catalog;
using PanelForge.Application.Features.Chapters.Commands.ApproveChapter;
using PanelForge.Application.Features.Chapters.Commands.HandOffChapter;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using PanelForge.API.Common.Attributes;
using PanelForge.API.Controllers;
using PanelForge.Application.Features.Chapters.Commands.PublishChapter;
using PanelForge.Application.Features.Chapters.Commands.ReopenChapter;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.Chapters.Queries.GetChapterReviews;
using PanelForge.Application.Features.Chapters.Queries.GetChapterSnapshot;
using PanelForge.Application.Features.Chapters.Queries.GetChapterSnapshots;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Chapters;

/// <summary>
/// Họp tuần 5, core flow đoạn cuối: Producer duyệt chương → Publisher duyệt và lên lịch (hoặc từ chối) → Reader đọc theo lịch.
/// </summary>
public class ChapterPublishFlowTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    // Marten giả: GetAsync trả null nên snapshot ghi CanvasStreamVersion = -1
    private readonly Mock<IPageRepository> _pages = new();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _publisherId = Guid.NewGuid();
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;
    private readonly Page _page;

    public ChapterPublishFlowTests()
    {
        var studio = StudioWorkspace.Create("Studio Moon", _producerId);
        _db.StudioWorkspaces.Add(studio);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(studio.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(studio.Id, _publisherId, WorkspaceRole.Publisher));

        _series = DomainSeries.Create(studio.Id, "Moon Blade", ReadingDirection.RightToLeft, genre: "Fantasy");
        _db.Series.Add(_series);

        _chapter = Chapter.Create(_series.Id, 1, "Khởi đầu").InProduction();
        _db.Chapters.Add(_chapter);

        _page = Page.CreateNew(_chapter.Id, 1, default, 1200, 1800, 300);
        _db.Pages.Add(_page);

        _db.SaveChanges();
    }

    private Task<Result<ChapterReviewDto>> Approve() =>
        new ApproveChapterCommandHandler(_db, _pages.Object).Handle(new ApproveChapterCommand(_chapter.Id, _producerId), default);
    private Task<Result<ChapterReviewDto>> HandOff(Guid? userId = null) =>
        new HandOffChapterCommandHandler(_db).Handle(new HandOffChapterCommand(_chapter.Id, userId ?? _producerId), default);

    /// <summary>Publisher phát hành; mặc định đã chốt ấn bản gốc là Free trước (D4).</summary>
    private Task<Result<ChapterReviewDto>> Publish(DateTime? at = null, bool configureOriginalEdition = true)
    {
        if (configureOriginalEdition)
        {
            foreach (var ed in _db.ChapterEditions.Where(e => e.ChapterId == _chapter.Id).ToList().Where(e => !e.IsMonetizationConfigured))
                ed.SetMonetization(isPaid: false, priceVnd: 0m, freePreviewPages: 0, configuredById: _publisherId);
            _db.SaveChanges();
        }
        return new PublishChapterCommandHandler(_db).Handle(new PublishChapterCommand(_chapter.Id, _publisherId, at), default);
    }

    private Task<Result<ChapterReviewDto>> Reopen(Guid userId, string? comment) =>
        new ReopenChapterCommandHandler(_db).Handle(new ReopenChapterCommand(_chapter.Id, userId, comment), default);

    [Fact]
    public async Task Approve_ShouldMoveToApproved_RecordHistory_AndNotifyCrew_NotPublisher()
    {
        var artistId = Guid.NewGuid();
        var stageId = Guid.NewGuid();
        var lot = StageTaskLot.Create(_series.Id, _chapter.Id, stageId, artistId, WorkspaceRole.Artist, _producerId, "Vẽ trang 1", null);
        var cell = StageTask.Create(_series.Id, _chapter.Id, stageId, _page.Id);
        cell.AssignTo(lot.Id, prerequisitesApproved: true);
        cell.Start(prerequisitesApproved: true);
        cell.Submit(null, isApprovalGate: false);
        _db.AddRange(lot, cell);
        await _db.SaveChangesAsync();

        var result = await Approve();

        result.IsSuccess.Should().BeTrue();
        result.Value!.Action.Should().Be(ChapterReviewAction.ProducerApproved);
        _chapter.Status.Should().Be(ChapterStatus.ChapterApproved);

        // Publisher should NOT receive notification at approval
        _db.Notifications.Should().NotContain(n => n.Type == NotificationType.ChapterReadyForPublication);

        // Production crew should receive AssignmentApproved notification
        _db.Notifications.Should().ContainSingle(n =>
            n.UserId == artistId && n.Type == NotificationType.AssignmentApproved && n.ChapterId == _chapter.Id);

        // Publisher receives notification only after HandOff
        var handOffResult = await HandOff();
        handOffResult.IsSuccess.Should().BeTrue();
        _db.Notifications.Should().ContainSingle(n =>
            n.UserId == _publisherId && n.Type == NotificationType.ChapterHandedOff && n.ChapterId == _chapter.Id);
    }

    [Fact]
    public async Task Approve_Twice_SecondReturnsConflict()
    {
        var first = await Approve();
        var second = await Approve();

        first.IsSuccess.Should().BeTrue(first.ErrorMessage);
        second.IsSuccess.Should().BeFalse();
        second.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _chapter.VersionVector.Should().Be(1);
        new ApproveChapterCommand(_chapter.Id, _producerId).Should().BeAssignableTo<ITransactionalCommand>();
    }

    [Fact]
    public async Task Approve_WhenSnapshotStreamLookupFails_DoesNotSwallowError()
    {
        _pages.Setup(p => p.GetStreamVersionsAsync(
                It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("snapshot stream failed"));

        var act = Approve;

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("snapshot stream failed");
    }

    [Fact]
    public async Task Approve_WhenChapterHasNoPage_ShouldConflict()
    {
        var empty = Chapter.Create(_series.Id, 2).InProduction();
        _db.Chapters.Add(empty);
        await _db.SaveChangesAsync();

        var result = await new ApproveChapterCommandHandler(_db, _pages.Object).Handle(new ApproveChapterCommand(empty.Id, _producerId), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        empty.Status.Should().Be(ChapterStatus.InProduction);
    }

    [Fact]
    public async Task Approve_WhenTaskGridCellNotApproved_ShouldConflict()
    {
        var stageId = Guid.NewGuid();
        var lot = StageTaskLot.Create(_series.Id, _chapter.Id, stageId, Guid.NewGuid(), WorkspaceRole.Artist, Guid.NewGuid(), "Vẽ trang 1", null);
        var cell = StageTask.Create(_series.Id, _chapter.Id, stageId, _page.Id);
        cell.AssignTo(lot.Id);
        _db.AddRange(lot, cell);
        await _db.SaveChangesAsync();

        var result = await Approve();

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _chapter.Status.Should().Be(ChapterStatus.InProduction);
        _db.ChapterReviews.Should().BeEmpty();
    }

    [Fact]
    public async Task Approve_WhenApprovedWorkHasUnresolvedImpactFlag_ShouldConflict()
    {
        var stageId = Guid.NewGuid();
        var lot = StageTaskLot.Create(_series.Id, _chapter.Id, stageId, Guid.NewGuid(), WorkspaceRole.Artist, Guid.NewGuid(), "Vẽ trang 1", null);
        var work = StageTask.Create(_series.Id, _chapter.Id, stageId, _page.Id);
        work.AssignTo(lot.Id, prerequisitesApproved: true);
        work.Start(prerequisitesApproved: true);
        work.Submit(null, isApprovalGate: true);
        work.OpenReview(Guid.NewGuid());
        work.Approve();
        work.MarkInputOutdated("Kịch bản trang 1 đã đổi");
        _db.AddRange(lot, work);
        await _db.SaveChangesAsync();

        var gate = await new PanelForge.Application.Features.Chapters.Queries.GetChapterLockGate.GetChapterLockGateQueryHandler(_db)
            .Handle(new(_chapter.Id), default);

        gate.Value!.Items.Should().Contain(i => i.Code == "IMPACT_FLAGS" && i.Blocking && i.Count == 1);
        (await Approve()).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _chapter.Status.Should().Be(ChapterStatus.InProduction);
    }

    [Fact]
    public async Task LockGate_PageWithoutProductionWork_IsWarningOnly()
    {
        var gate = await new PanelForge.Application.Features.Chapters.Queries.GetChapterLockGate.GetChapterLockGateQueryHandler(_db)
            .Handle(new(_chapter.Id), default);

        gate.Value!.CanApprove.Should().BeTrue();
        gate.Value.Items.Should().Contain(i => i.Code == "PAGES_WITHOUT_WORK" && !i.Blocking && i.Count == 1);
    }

    [Fact]
    public async Task LockGate_PageAssignedOnTaskGrid_CountsAsHavingWork()
    {
        var stageId = Guid.NewGuid();
        var lot = StageTaskLot.Create(_chapter.SeriesId, _chapter.Id, stageId, Guid.NewGuid(), WorkspaceRole.Artist,
            Guid.NewGuid(), null, null);
        var task = StageTask.Create(_chapter.SeriesId, _chapter.Id, stageId, _page.Id);
        task.AssignTo(lot.Id);
        _db.AddRange(lot, task);
        await _db.SaveChangesAsync();

        var gate = await new PanelForge.Application.Features.Chapters.Queries.GetChapterLockGate.GetChapterLockGateQueryHandler(_db)
            .Handle(new(_chapter.Id), default);

        gate.Value!.Items.Should().NotContain(i => i.Code == "PAGES_WITHOUT_WORK");
    }

    [Fact]
    public async Task Approve_WhenChangeRequestStillOpen_ShouldConflict()
    {
        _db.ChangeRequests.Add(ChangeRequest.Create(
            Guid.NewGuid(), _chapter.Id, null, Guid.NewGuid(), _producerId, "Sửa lại nét vẽ"));
        await _db.SaveChangesAsync();

        (await Approve()).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task Approve_WhenBlockingConsistencyFindingOpen_ShouldConflict_UntilTriaged()
    {
        // Finding AI: lượt kiểm bằng code lúc duyệt không tự đóng loại này, chỉ người triage được
        var blocking = ConsistencyFinding.Create(_chapter.Id, "AI_CONTINUITY_CHARACTER", ConsistencyFindingSeverity.Blocking,
            "Cảnh 1, dòng 1: người nói không phải nhân vật.", "fp-1");
        _db.ConsistencyFindings.AddRange(blocking, ConsistencyFinding.Create(
            _chapter.Id, "SPEAKER_MISSING", ConsistencyFindingSeverity.Warning, "Cảnh 1, dòng 2: thiếu người nói.", "fp-2"));
        await _db.SaveChangesAsync();

        var blocked = await Approve();
        blocked.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        blocked.ErrorMessage.Should().Contain("1 lỗi nhất quán");
        _chapter.Status.Should().Be(ChapterStatus.InProduction);

        // Editor bỏ qua có lý do (BR-21) → cổng mở; lỗi Warning còn mở không chặn
        blocking.Triage(ConsistencyFindingStatus.Ignored, "Cảnh trong mơ", Guid.NewGuid());
        await _db.SaveChangesAsync();
        (await Approve()).IsSuccess.Should().BeTrue();
    }

    /// <summary>Chưa ai bấm "Kiểm tra" nhưng script đang có lỗi chặn: duyệt tự kiểm và chặn; script hết lỗi thì lỗi cũ thành Stale và duyệt qua.</summary>
    [Fact]
    public async Task Approve_RunsScriptCheck_BlocksNeverCheckedChapter_ThenPassesOnceFixed()
    {
        var scene = Scene.Create(_chapter.Id, 1);
        var bible = PanelForge.Domain.Entities.Bible.SeriesBible.Create(_series.Id, _series.WorkspaceId, "Bible");
        bible.AddEntry(BibleEntryCategory.Location, "CASTLE", "Castle", "Lâu đài");
        var line = ScriptLine.Create(scene.Id, 1, "I am the castle.", speakerLabel: "Castle");
        _db.Scenes.Add(scene);
        _db.SeriesBibles.Add(bible);
        _db.ScriptLines.Add(line);
        await _db.SaveChangesAsync();
        _db.ConsistencyFindings.Should().BeEmpty("chưa từng chạy kiểm");

        var blocked = await Approve();
        blocked.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _db.ConsistencyFindings.Should().Contain(f => f.RuleCode == "SPEAKER_NOT_CHARACTER" && f.Status == ConsistencyFindingStatus.Open);

        line.UpdateContent("The castle stands silent.", "Lâu đài im lặng.");
        await _db.SaveChangesAsync();
        (await Approve()).IsSuccess.Should().BeTrue();
        _db.ConsistencyFindings.Single(f => f.RuleCode == "SPEAKER_NOT_CHARACTER").Status.Should().Be(ConsistencyFindingStatus.Stale);
    }

    [Fact]
    public async Task Publish_BeforeProducerApproval_ShouldConflict()
    {
        (await Publish()).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _chapter.Status.Should().Be(ChapterStatus.InProduction);
    }

    [Fact]
    public async Task HandOff_NotifiesStudioPublishers_WithoutAddingThemToSeries()
    {
        await Approve();
        await HandOff();

        // Spec Q44: Publisher là vai cấp Studio, quyền phủ mọi Series nên không cần dòng series_members
        _db.SeriesMembers.Where(m => m.SeriesId == _chapter.SeriesId && m.UserId == _publisherId).Should().BeEmpty();
        _db.Notifications.Should().Contain(n => n.UserId == _publisherId && n.Type == NotificationType.ChapterHandedOff);
    }

    [Fact]
    public async Task Publish_InThePast_ShouldFailValidation()
    {
        await Approve();
        await HandOff();

        var result = await Publish(DateTime.UtcNow.AddDays(-1));

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        _chapter.Status.Should().Be(ChapterStatus.ChapterApproved);
    }

    [Fact]
    public async Task Publish_Scheduled_ShouldHideFromReaderUntilDue()
    {
        await Approve();
        await HandOff();
        var due = DateTime.UtcNow.AddDays(3);

        var result = await Publish(due);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Action.Should().Be(ChapterReviewAction.PublisherPublished);
        result.Value.ScheduledAt.Should().BeCloseTo(due, TimeSpan.FromSeconds(1));
        _chapter.Status.Should().Be(ChapterStatus.HandedOffAndPublished);
        _db.Notifications.Should().Contain(n => n.UserId == _producerId && n.Type == NotificationType.ChapterPublished);

        // Chưa đến giờ: Reader không thấy chương, không thấy Series trong catalog
        (await new GetPublicChapterQueryHandler(_db, Mock.Of<ICurrentUserService>()).Handle(new GetPublicChapterQuery(_chapter.Id), default))
            .ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        (await new GetPublicCatalogQueryHandler(_db).Handle(new GetPublicCatalogQuery(), default))
            .Value!.TotalCount.Should().Be(0);
        (await new GetPublicSeriesDetailQueryHandler(_db, Mock.Of<ICurrentUserService>()).Handle(new GetPublicSeriesDetailQuery(_series.Id), default))
            .ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    [Fact]
    public async Task Publish_Now_ShouldLetReaderReadPagesInSeriesReadingDirection()
    {
        await Approve();
        await HandOff();
        (await Publish()).IsSuccess.Should().BeTrue();

        var read = await new GetPublicChapterQueryHandler(_db, Mock.Of<ICurrentUserService>()).Handle(new GetPublicChapterQuery(_chapter.Id), default);

        read.IsSuccess.Should().BeTrue();
        read.Value!.ReadingDirection.Should().Be(ReadingDirection.RightToLeft);
        read.Value.Pages.Should().ContainSingle().Which.PageNumber.Should().Be(1);
        read.Value.Pages[0].ImageUrl.Should().BeNull("trang chưa có artwork");

        (await new GetPublicCatalogQueryHandler(_db).Handle(new GetPublicCatalogQuery(), default))
            .Value!.Items.Should().ContainSingle().Which.Id.Should().Be(_series.Id);
    }

    [Fact]
    public async Task Reopen_WithoutReason_ShouldFailValidation()
    {
        await Approve();

        (await Reopen(_producerId, "  ")).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        _chapter.Status.Should().Be(ChapterStatus.ChapterApproved);
    }

    [Fact]
    public async Task Reopen_ByPublisher_ShouldReturnForbidden()
    {
        await Approve();

        var result = await Reopen(_publisherId, "Trang 3 thiếu chữ");

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        result.ErrorMessage.Should().Contain("Chỉ Producer");
        _chapter.Status.Should().Be(ChapterStatus.ChapterApproved);
    }

    [Fact]
    public async Task Reopen_ByProducer_ShouldRecordProducerReopened()
    {
        await Approve();

        (await Reopen(_producerId, "Cần sửa lại cảnh mở đầu")).Value!.Action.Should().Be(ChapterReviewAction.ProducerReopened);
    }

    [Fact]
    public async Task Reopen_AfterPublished_ShouldConflict()
    {
        await Approve();
        await HandOff();
        await Publish();

        (await Reopen(_producerId, "Muốn sửa")).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _chapter.Status.Should().Be(ChapterStatus.HandedOffAndPublished);
    }

    [Fact]
    public async Task History_ShouldKeepEveryDecisionInOrder()
    {
        await Approve();
        await Reopen(_producerId, "Chưa đạt");
        await Approve();
        await HandOff();
        await Publish();

        var history = await new GetChapterReviewsQueryHandler(_db).Handle(new GetChapterReviewsQuery(_chapter.Id), default);

        history.Value!.Select(r => r.Action).Should().Equal(
            ChapterReviewAction.ProducerApproved,
            ChapterReviewAction.ProducerReopened,
            ChapterReviewAction.ProducerApproved,
            ChapterReviewAction.ProducerHandedOff,
            ChapterReviewAction.PublisherPublished);
    }

    [Fact]
    public async Task Approve_ShouldCreateSnapshot_AndReapproveAppendsNewOne_KeepingOldUnchanged()
    {
        (await Approve()).IsSuccess.Should().BeTrue();

        var first = _db.ChapterSnapshots.Single();
        first.SnapshotNumber.Should().Be(1);
        first.CreatedByUserId.Should().Be(_producerId);
        first.ManifestJson.Should().Contain(_page.Id.ToString());
        var firstHash = first.ManifestHash;

        (await Reopen(_producerId, "Sửa lại trang 1")).IsSuccess.Should().BeTrue();
        (await Approve()).IsSuccess.Should().BeTrue();

        var all = _db.ChapterSnapshots.Where(s => s.ChapterId == _chapter.Id).OrderBy(s => s.SnapshotNumber).ToList();
        all.Select(s => s.SnapshotNumber).Should().Equal(1, 2);
        all[0].ManifestHash.Should().Be(firstHash, "snapshot cũ không bị sửa (BR-01)");
    }

    [Fact]
    public async Task Approve_WhenBlocked_ShouldNotCreateSnapshot()
    {
        var empty = Chapter.Create(_series.Id, 2).InProduction();
        _db.Chapters.Add(empty);
        await _db.SaveChangesAsync();

        (await new ApproveChapterCommandHandler(_db, _pages.Object)
            .Handle(new ApproveChapterCommand(empty.Id, _producerId), default)).IsSuccess.Should().BeFalse();

        _db.ChapterSnapshots.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSnapshots_ShouldListNewestFirst_AndDetailVerifiesHash()
    {
        await Approve();
        await Reopen(_producerId, "Sửa lại");
        await Approve();

        var list = await new GetChapterSnapshotsQueryHandler(_db).Handle(new GetChapterSnapshotsQuery(_chapter.Id), default);
        list.IsSuccess.Should().BeTrue();
        list.Value!.Select(s => (s.SnapshotNumber, s.IsLatest)).Should().Equal((2, true), (1, false));

        var old = list.Value![1];
        var detail = await new GetChapterSnapshotQueryHandler(_db).Handle(new GetChapterSnapshotQuery(_chapter.Id, old.Id), default);
        detail.IsSuccess.Should().BeTrue();
        detail.Value!.HashVerified.Should().BeTrue();
        detail.Value.Snapshot.IsLatest.Should().BeFalse();
        detail.Value.Manifest.GetProperty("pages").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task GetSnapshot_FromAnotherChapter_ShouldBeNotFound()
    {
        await Approve();
        var snapshot = _db.ChapterSnapshots.Single();
        var other = Chapter.Create(_series.Id, 2).InProduction();
        _db.Chapters.Add(other);
        await _db.SaveChangesAsync();

        var result = await new GetChapterSnapshotQueryHandler(_db).Handle(new GetChapterSnapshotQuery(other.Id, snapshot.Id), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    [Fact]
    public async Task HandOff_HappyPath_ShouldSetIsHandedOff_RecordHistory_AndNotifyPublisher()
    {
        await Approve();

        var result = await HandOff();

        result.IsSuccess.Should().BeTrue();
        result.Value!.Action.Should().Be(ChapterReviewAction.ProducerHandedOff);
        _chapter.IsHandedOff.Should().BeTrue();
        _chapter.HandedOffAt.Should().NotBeNull();
        _chapter.HandedOffById.Should().Be(_producerId);
        _chapter.Status.Should().Be(ChapterStatus.ChapterApproved);

        _db.Notifications.Should().Contain(n =>
            n.UserId == _publisherId && n.Type == NotificationType.ChapterHandedOff && n.ChapterId == _chapter.Id);
    }

    [Fact]
    public async Task HandOff_WhenNotInChapterApprovedState_ShouldConflict()
    {
        // Chạy khi chapter đang InProduction
        var result = await HandOff();

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _chapter.IsHandedOff.Should().BeFalse();
    }

    [Fact]
    public async Task Publish_BeforeHandOff_ShouldConflict()
    {
        await Approve();

        var result = await Publish();

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("chưa được Producer bàn giao");
        _chapter.Status.Should().Be(ChapterStatus.ChapterApproved);
    }

    [Fact]
    public async Task Reopen_ByProducer_AfterHandOff_ShouldResetHandOff_AndReturnToInProduction()
    {
        await Approve();
        await HandOff();
        _chapter.IsHandedOff.Should().BeTrue();

        var result = await Reopen(_producerId, "Producer cần sửa lại trang 1");

        result.IsSuccess.Should().BeTrue();
        _chapter.Status.Should().Be(ChapterStatus.InProduction);
        _chapter.IsHandedOff.Should().BeFalse();
        _chapter.HandedOffAt.Should().BeNull();
    }

    [Fact]
    public void Controller_RoleAuthorizationRules_EnforceProducerAndPublisherBoundaries()
    {
        // 1. ChaptersController.HandOffChapter must require Producer
        var handOffMethod = typeof(ChaptersController).GetMethod(nameof(ChaptersController.HandOffChapter));
        var handOffAttr = handOffMethod!.GetCustomAttribute<RequireWorkspaceRoleAttribute>();
        handOffAttr.Should().NotBeNull();

        // 2. ChaptersController.ReopenChapter must require Producer only
        var reopenMethod = typeof(ChaptersController).GetMethod(nameof(ChaptersController.ReopenChapter));
        var reopenAttr = reopenMethod!.GetCustomAttribute<RequireWorkspaceRoleAttribute>();
        reopenAttr.Should().NotBeNull();

        // 3. ChaptersController.PublishChapter and ScheduleChapter must require Publisher
        var publishMethod = typeof(ChaptersController).GetMethod(nameof(ChaptersController.PublishChapter));
        var publishAttr = publishMethod!.GetCustomAttribute<RequireWorkspaceRoleAttribute>();
        publishAttr.Should().NotBeNull();

        var scheduleMethod = typeof(ChaptersController).GetMethod(nameof(ChaptersController.ScheduleChapter));
        var scheduleAttr = scheduleMethod!.GetCustomAttribute<RequireWorkspaceRoleAttribute>();
        scheduleAttr.Should().NotBeNull();

        // 4. WorkspacePaymentsController role rules (Q13, Q44: writes are Admin-only)
        var payCtrlAttr = typeof(WorkspacePaymentsController).GetCustomAttribute<AuthorizeAttribute>();
        payCtrlAttr.Should().NotBeNull();

        var approveMethod = typeof(WorkspacePaymentsController).GetMethod(nameof(WorkspacePaymentsController.ApprovePayment));
        var approveAttr = approveMethod!.GetCustomAttribute<AuthorizeAttribute>();
        approveAttr.Should().NotBeNull();
        approveAttr!.Roles.Should().Be("Admin");

        var rejectMethod = typeof(WorkspacePaymentsController).GetMethod(nameof(WorkspacePaymentsController.RejectPayment));
        var rejectAttr = rejectMethod!.GetCustomAttribute<AuthorizeAttribute>();
        rejectAttr.Should().NotBeNull();
        rejectAttr!.Roles.Should().Be("Admin");
    }

    [Fact]
    public async Task Publish_WithoutFreeOrPaidConfigured_IsBlocked_D4()
    {
        await Approve();
        await HandOff();

        var result = await Publish(configureOriginalEdition: false);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _chapter.Status.Should().Be(ChapterStatus.ChapterApproved);
    }

    [Fact]
    public async Task PublishEditionById_OriginalEdition_ShouldPublishSuccessfully()
    {
        await Approve();
        await HandOff();
        var origEdition = _db.ChapterEditions.Single(e => e.ChapterId == _chapter.Id && e.LanguageCode == "vi");
        origEdition.SetMonetization(isPaid: false, priceVnd: 0m, freePreviewPages: 0, configuredById: _publisherId);
        await _db.SaveChangesAsync();

        var result = await new PanelForge.Application.Features.Chapters.Commands.Editions.PublishEditionByIdCommandHandler(_db)
            .Handle(new(origEdition.Id, _publisherId, PublishAt: null, IsSchedule: false), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Action.Should().Be(ChapterReviewAction.PublisherPublished);
        _chapter.Status.Should().Be(ChapterStatus.HandedOffAndPublished);
        origEdition.Status.Should().Be(EditionStatus.Published);
    }

    [Fact]
    public async Task ScheduleEditionById_OriginalEdition_ShouldScheduleSuccessfully()
    {
        await Approve();
        await HandOff();
        var origEdition = _db.ChapterEditions.Single(e => e.ChapterId == _chapter.Id && e.LanguageCode == "vi");
        origEdition.SetMonetization(isPaid: false, priceVnd: 0m, freePreviewPages: 0, configuredById: _publisherId);
        await _db.SaveChangesAsync();
        var due = DateTime.UtcNow.AddDays(2);

        var result = await new PanelForge.Application.Features.Chapters.Commands.Editions.PublishEditionByIdCommandHandler(_db)
            .Handle(new(origEdition.Id, _publisherId, PublishAt: due, IsSchedule: true), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.ScheduledAt.Should().BeCloseTo(due, TimeSpan.FromSeconds(1));
        _chapter.Status.Should().Be(ChapterStatus.HandedOffAndPublished);
        origEdition.Status.Should().Be(EditionStatus.Published);
    }

    [Fact]
    public async Task PublishEditionById_WithoutMonetizationConfigured_ShouldConflict_D4()
    {
        await Approve();
        await HandOff();
        var origEdition = _db.ChapterEditions.Single(e => e.ChapterId == _chapter.Id && e.LanguageCode == "vi");

        var result = await new PanelForge.Application.Features.Chapters.Commands.Editions.PublishEditionByIdCommandHandler(_db)
            .Handle(new(origEdition.Id, _publisherId, PublishAt: null, IsSchedule: false), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _chapter.Status.Should().Be(ChapterStatus.ChapterApproved);
    }

    [Fact]
    public async Task PublishEditionById_TranslationRequiresItsOwnHandover()
    {
        await Approve();
        await HandOff();

        var snapshot = _db.ChapterSnapshots.Single();
        var translatedEdition = ChapterEdition.Create(_chapter.Id, "en");
        translatedEdition.Approve(snapshot.Id, _producerId);
        translatedEdition.SetMonetization(isPaid: false, priceVnd: 0m, freePreviewPages: 0, configuredById: _publisherId);
        _db.ChapterEditions.Add(translatedEdition);
        await _db.SaveChangesAsync();

        var result = await new PanelForge.Application.Features.Chapters.Commands.Editions.PublishEditionByIdCommandHandler(_db)
            .Handle(new(translatedEdition.Id, _publisherId, PublishAt: null), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("bàn giao ấn bản 'en'");
        translatedEdition.Status.Should().Be(EditionStatus.Approved);
    }

    [Fact]
    public async Task PublishEditionById_TranslatedEdition_SchedulesIndependently_ThenGoesLiveOnlyAtTime_GAP01()
    {
        await Approve();
        await HandOff();
        await Publish();

        var snapshot = _db.ChapterSnapshots.Single();
        var enEdition = ChapterEdition.Create(_chapter.Id, "en");
        enEdition.Approve(snapshot.Id, _producerId);
        enEdition.SetMonetization(isPaid: false, priceVnd: 0m, freePreviewPages: 0, configuredById: _publisherId);
        enEdition.HandOver(_producerId);
        _db.ChapterEditions.Add(enEdition);
        await _db.SaveChangesAsync();

        var handler = new PanelForge.Application.Features.Chapters.Commands.Editions.PublishEditionByIdCommandHandler(_db);

        var missingTime = await handler.Handle(
            new(enEdition.Id, _publisherId, PublishAt: null, IsSchedule: true), default);
        missingTime.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        enEdition.Status.Should().Be(EditionStatus.Approved);

        var scheduleResult = await handler.Handle(
            new(enEdition.Id, _publisherId, PublishAt: DateTime.UtcNow.AddDays(1), IsSchedule: true), default);
        scheduleResult.IsSuccess.Should().BeTrue();
        enEdition.Status.Should().Be(EditionStatus.Published);

        // Chưa tới giờ hẹn: Reader chỉ thấy bản gốc
        (await PanelForge.Application.Features.Catalog.ChapterReadAccess.AvailableLanguagesAsync(_db, _chapter.Id, default))
            .Should().NotContain("en");
        (await PanelForge.Application.Features.Catalog.ChapterReadAccess.AvailableLanguagesAsync(
                _db, _chapter.Id, default, DateTime.UtcNow.AddDays(2)))
            .Should().Contain("en");
    }

    [Fact]
    public async Task PublishEditionById_UnknownId_ShouldReturnNotFound()
    {
        var result = await new PanelForge.Application.Features.Chapters.Commands.Editions.PublishEditionByIdCommandHandler(_db)
            .Handle(new(Guid.NewGuid(), _publisherId, PublishAt: null, IsSchedule: false), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    [Fact]
    public void EditionPublishAndScheduleEndpoints_MustBePublisherOnly()
    {
        var publishAttr = typeof(ChaptersController)
            .GetMethod(nameof(ChaptersController.PublishEdition))!
            .GetCustomAttribute<AuthorizeAttribute>();
        publishAttr.Should().NotBeNull();
        publishAttr!.Roles.Should().Be("Publisher");

        var scheduleAttr = typeof(ChaptersController)
            .GetMethod(nameof(ChaptersController.ScheduleEdition))!
            .GetCustomAttribute<AuthorizeAttribute>();
        scheduleAttr.Should().NotBeNull();
        scheduleAttr!.Roles.Should().Be("Publisher");
    }
}

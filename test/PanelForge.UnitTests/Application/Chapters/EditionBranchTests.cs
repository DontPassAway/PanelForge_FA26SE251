using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.Chapters.Queries.GetEditionPages;
using PanelForge.Application.Features.Chapters.Queries.GetMyEditionTasks;
using PanelForge.Application.Features.Chapters.Queries.GetTranslationWorkspace;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Chapters;

/// <summary>BR-34: ấn bản dịch rẽ nhánh từ bản gốc — mở/giao việc, lớp bóng riêng, quyền theo người được giao.</summary>
public class EditionBranchTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IPageRepository> _pages = new();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _lettererId = Guid.NewGuid();
    private readonly Guid _otherLettererId = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;
    private readonly Page _page;
    private readonly Guid _balloonId;

    public EditionBranchTests()
    {
        var studio = StudioWorkspace.Create("Studio Moon", _producerId);
        _db.StudioWorkspaces.Add(studio);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(studio.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(studio.Id, _lettererId, WorkspaceRole.Member),
            WorkspaceMember.Create(studio.Id, _otherLettererId, WorkspaceRole.Member),
            WorkspaceMember.Create(studio.Id, _editorId, WorkspaceRole.Member));

        _series = DomainSeries.Create(studio.Id, "Moon Blade", ReadingDirection.RightToLeft, genre: "Fantasy");
        _series.SetLanguages("vi", ["vi", "en"]);
        _db.Series.Add(_series);
        _db.SeriesMembers.AddRange(
            SeriesMember.Create(_series.Id, _lettererId, WorkspaceRole.Letterer),
            SeriesMember.Create(_series.Id, _otherLettererId, WorkspaceRole.Letterer),
            SeriesMember.Create(_series.Id, _editorId, WorkspaceRole.Editor));

        _chapter = Chapter.Create(_series.Id, 1, "Khởi đầu").InProduction();
        _chapter.Approve();
        _db.Chapters.Add(_chapter);

        _page = Page.CreateNew(_chapter.Id, 1, default, 1200, 1800, 300);
        _page.AddElement("SPEECH_BALLOON", 50, 50, 200, 100, 1, _producerId, content: "Xin chào");
        _balloonId = _page.Elements.Keys.Single();
        _db.Pages.Add(_page);
        _pages.Setup(p => p.GetAsync(_page.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_page);

        _db.ChapterEditions.Add(ChapterEdition.Create(_chapter.Id, "en"));
        _db.SaveChanges();
    }

    private Task<Result<ChapterEditionDto>> Open(Guid by, Guid assignee) =>
        new OpenEditionCommandHandler(_db, _pages.Object).Handle(new OpenEditionCommand(_chapter.Id, "en", assignee, by), default);

    private Task<Result<TranslationElementDto>> Upsert(Guid by, Guid? elementId, string? text, int? expected = null) =>
        new UpsertTranslationElementCommandHandler(_db, _pages.Object).Handle(new UpsertTranslationElementCommand(
            _page.Id, "en", elementId, "SPEECH_BALLOON", 60, 60, 220, 110, 0, 2, text, null, null, expected, by), default);

    [Fact]
    public void Domain_Branch_CopiesTextBalloonsAndLegacyTranslation_Once()
    {
        _page.UpdateElementTranslation(_balloonId, "en", "Hello", _producerId);

        _page.BranchTranslationLayer("en", _producerId).Should().Be(1);
        _page.BranchTranslationLayer("en", _producerId).Should().Be(0);

        var copy = _page.ActiveTranslationLayer("en").Single();
        copy.SourceElementId.Should().Be(_balloonId);
        copy.SourceText.Should().Be("Xin chào");
        copy.Content.Should().Be("Hello");
        copy.X.Should().Be(50);
        _page.Elements.Should().HaveCount(1, "lớp bản dịch tách khỏi bóng gốc");
    }

    [Fact]
    public void Domain_Upsert_KeepsOverflowAckOnlyWhileTextAndBoxUnchanged()
    {
        _page.BranchTranslationLayer("en", _producerId);
        var id = _page.ActiveTranslationLayer("en").Single().ElementId;

        _page.UpsertTranslationElement("en", id, "SPEECH_BALLOON", 50, 50, 200, 100, 0, 1, "Hi", null, "Tên riêng dài", _lettererId);
        _page.UpsertTranslationElement("en", id, "SPEECH_BALLOON", 70, 50, 200, 100, 0, 1, "Hi", null, null, _lettererId);
        _page.TranslationLayers["en"][id].OverflowAckReason.Should().Be("Tên riêng dài", "chỉ dời vị trí");

        _page.UpsertTranslationElement("en", id, "SPEECH_BALLOON", 70, 50, 200, 100, 0, 1, "Hello", null, null, _lettererId);
        _page.TranslationLayers["en"][id].OverflowAckReason.Should().BeNull("đổi chữ thì xác nhận cũ hết hiệu lực");
    }

    [Fact]
    public void Domain_Upsert_BySourceIdAddedAfterBranch_CreatesLinkedBalloonOnce()
    {
        _page.BranchTranslationLayer("en", _producerId);
        _page.AddElement("SPEECH_BALLOON", 300, 300, 200, 100, 2, _producerId, content: "Tạm biệt");
        var lateSourceId = _page.Elements.Keys.Single(k => k != _balloonId);

        var id = _page.UpsertTranslationElement("en", lateSourceId, "SPEECH_BALLOON", 300, 300, 200, 100, 0, 2, "Bye", null, null, _lettererId);
        var again = _page.UpsertTranslationElement("en", lateSourceId, "SPEECH_BALLOON", 300, 300, 200, 100, 0, 2, "Goodbye", null, null, _lettererId);

        again.Should().Be(id);
        var created = _page.TranslationLayers["en"][id];
        created.SourceElementId.Should().Be(lateSourceId);
        created.SourceText.Should().Be("Tạm biệt");
        created.Content.Should().Be("Goodbye");
        _page.ActiveTranslationLayer("en").Should().HaveCount(2);
    }

    [Fact]
    public async Task Open_ByNonProducer_IsForbidden()
    {
        var result = await Open(_lettererId, _lettererId);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        _page.TranslationLayers.Should().BeEmpty();
    }

    [Fact]
    public async Task PlatformAdmin_CannotOpenEdition_OrChangeAssignee()
    {
        var admin = User.Create("admin@test.com", "Admin", role: SystemRole.Admin);
        _db.Users.Add(admin);
        _db.SaveChanges();

        (await Open(admin.Id, _lettererId)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        _page.TranslationLayers.Should().BeEmpty();

        await Open(_producerId, _lettererId);
        var reassign = await new AssignEditionCommandHandler(_db).Handle(
            new AssignEditionCommand(_chapter.Id, "en", _otherLettererId, admin.Id), default);
        reassign.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        _db.ChapterEditions.Single(e => e.LanguageCode == "en").AssigneeUserId.Should().Be(_lettererId);
    }

    [Fact]
    public async Task Open_AssigneeWithoutLettererRole_IsRejected()
    {
        var result = await Open(_producerId, _editorId);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        result.ErrorMessage.Should().Contain("Letterer");
    }

    [Fact]
    public async Task Open_WhenChapterInProduction_AndAllArtStagesApproved_ReturnsSuccess_200()
    {
        var chap = Chapter.Create(_series.Id, 10, "Chương Đang Vẽ").InProduction();
        _db.Chapters.Add(chap);
        var page = Page.CreateNew(chap.Id, 1, default, 1200, 1800, 300);
        _db.Pages.Add(page);

        var pipeline = PipelineDefinition.Create(Guid.NewGuid(), "Art Pipeline", seriesId: _series.Id);
        var sPencil = pipeline.AddStage("Pencil", "pencil", 1, "#3B82F6", WorkspaceRole.Artist);
        var sLetter = pipeline.AddStage("Letter", "letter", 2, "#EC4899", WorkspaceRole.Letterer);
        _db.PipelineDefinitions.Add(pipeline);
        _db.PipelineStages.AddRange(sPencil, sLetter);
        _series.SetPipelineDefinition(pipeline.Id);

        var task = StageTask.Create(_series.Id, chap.Id, sPencil.Id, page.Id);
        task.AssignTo(Guid.NewGuid(), true);
        task.Start(true);
        task.Submit(Guid.NewGuid(), isApprovalGate: true);
        task.OpenReview(_editorId);
        task.Approve();
        _db.StageTasks.Add(task);
        _db.SaveChanges();

        _pages.Setup(p => p.GetAsync(page.Id, It.IsAny<CancellationToken>())).ReturnsAsync(page);

        var cmd = new OpenEditionCommand(chap.Id, "en", _lettererId, _producerId);
        var res = await new OpenEditionCommandHandler(_db, _pages.Object).Handle(cmd, default);

        res.IsSuccess.Should().BeTrue(res.ErrorMessage);
        res.Value!.IsOpened.Should().BeTrue();
    }

    [Fact]
    public async Task Open_WhenChapterInProduction_AndArtStageNotApproved_ReturnsConflict_409()
    {
        var chap = Chapter.Create(_series.Id, 11, "Chương Vẽ Dở").InProduction();
        _db.Chapters.Add(chap);
        var page = Page.CreateNew(chap.Id, 1, default, 1200, 1800, 300);
        _db.Pages.Add(page);

        var pipeline = PipelineDefinition.Create(Guid.NewGuid(), "Art Pipeline 2", seriesId: _series.Id);
        var sPencil = pipeline.AddStage("Pencil", "pencil", 1, "#3B82F6", WorkspaceRole.Artist);
        var sLetter = pipeline.AddStage("Letter", "letter", 2, "#EC4899", WorkspaceRole.Letterer);
        _db.PipelineDefinitions.Add(pipeline);
        _db.PipelineStages.AddRange(sPencil, sLetter);
        _series.SetPipelineDefinition(pipeline.Id);

        var task = StageTask.Create(_series.Id, chap.Id, sPencil.Id, page.Id);
        task.AssignTo(Guid.NewGuid(), true); // Status is Assigned, not Approved
        _db.StageTasks.Add(task);
        _db.SaveChanges();

        _pages.Setup(p => p.GetAsync(page.Id, It.IsAny<CancellationToken>())).ReturnsAsync(page);

        var cmd = new OpenEditionCommand(chap.Id, "en", _lettererId, _producerId);
        var res = await new OpenEditionCommandHandler(_db, _pages.Object).Handle(cmd, default);

        res.IsSuccess.Should().BeFalse();
        res.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        res.ErrorMessage.Should().Contain("Chưa đủ điều kiện mở ấn bản dịch");
    }

    [Fact]
    public async Task Open_ArtStagesDetectedByPipelineOrderNotName_AndOtherWorkspaceStagesIgnored()
    {
        var chap = Chapter.Create(_series.Id, 12, "Tên công đoạn tuỳ ý").InProduction();
        _db.Chapters.Add(chap);
        var page = Page.CreateNew(chap.Id, 1, default, 1200, 1800, 300);
        _db.Pages.Add(page);

        var pipeline = PipelineDefinition.Create(Guid.NewGuid(), "Quy trình riêng", seriesId: _series.Id);
        var sSketch = pipeline.AddStage("Phác hoạ nhanh", "buoc-1", 1, "#3B82F6", WorkspaceRole.Artist);
        var sShade = pipeline.AddStage("Đổ bóng", "buoc-2", 2, "#3B82F6", WorkspaceRole.Artist);
        var sLetter = pipeline.AddStage("Chữ", "buoc-3", 3, "#EC4899", WorkspaceRole.Letterer);
        _db.PipelineDefinitions.Add(pipeline);
        _db.PipelineStages.AddRange(sSketch, sShade, sLetter);

        // Quy trình của studio khác: không được tính vào điều kiện mở.
        var foreign = PipelineDefinition.Create(Guid.NewGuid(), "Studio khác", seriesId: Guid.NewGuid());
        var foreignStage = foreign.AddStage("Pencil", "pencil", 1, "#3B82F6", WorkspaceRole.Artist);
        _db.PipelineDefinitions.Add(foreign);
        _db.PipelineStages.Add(foreignStage);

        var sketch = ApprovedTask(chap.Id, sSketch.Id, page.Id);
        var shade = StageTask.Create(_series.Id, chap.Id, sShade.Id, page.Id);
        shade.AssignTo(Guid.NewGuid(), true);
        _db.StageTasks.AddRange(sketch, shade);
        _db.SaveChanges();
        _pages.Setup(p => p.GetAsync(page.Id, It.IsAny<CancellationToken>())).ReturnsAsync(page);

        var blocked = await new OpenEditionCommandHandler(_db, _pages.Object)
            .Handle(new OpenEditionCommand(chap.Id, "en", _lettererId, _producerId), default);
        blocked.ErrorCode.Should().Be(ResultErrorCodes.Conflict, "\"Đổ bóng\" đứng trước Chữ nên là công đoạn vẽ dù tên không chứa art/ink");
        blocked.ErrorMessage.Should().Contain("Đổ bóng").And.NotContain("Pencil");

        shade.Start(true);
        shade.Submit(Guid.NewGuid(), isApprovalGate: true);
        shade.OpenReview(_editorId);
        shade.Approve();
        _db.SaveChanges();

        var opened = await new OpenEditionCommandHandler(_db, _pages.Object)
            .Handle(new OpenEditionCommand(chap.Id, "en", _lettererId, _producerId), default);
        opened.IsSuccess.Should().BeTrue(opened.ErrorMessage);
    }

    private StageTask ApprovedTask(Guid chapterId, Guid stageId, Guid pageId)
    {
        var task = StageTask.Create(_series.Id, chapterId, stageId, pageId);
        task.AssignTo(Guid.NewGuid(), true);
        task.Start(true);
        task.Submit(Guid.NewGuid(), isApprovalGate: true);
        task.OpenReview(_editorId);
        task.Approve();
        return task;
    }

    [Fact]
    public async Task Open_WhenChapterInPreProduction_IsConflict()
    {
        var draft = Chapter.Create(_series.Id, 2, "Chưa xong");
        _db.Chapters.Add(draft);
        _db.SaveChanges();

        var result = await new OpenEditionCommandHandler(_db, _pages.Object)
            .Handle(new OpenEditionCommand(draft.Id, "en", _lettererId, _producerId), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task Open_BranchesLayer_AssignsAndNotifies()
    {
        var result = await Open(_producerId, _lettererId);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.IsOpened.Should().BeTrue();
        result.Value.AssigneeUserId.Should().Be(_lettererId);
        result.Value.Status.Should().Be(EditionStatus.Draft);
        _page.ActiveTranslationLayer("en").Should().ContainSingle(e => e.SourceElementId == _balloonId);
        _db.Notifications.Should().ContainSingle(n => n.UserId == _lettererId);
        _chapter.Status.Should().Be(ChapterStatus.ChapterApproved, "mở ấn bản không mở lại giai đoạn nào");

        (await Open(_producerId, _lettererId)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task Upsert_BeforeOpen_IsConflict()
    {
        var result = await Upsert(_lettererId, null, "Hello");

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task Upsert_OnlyAssignee_CanWrite_ProducerAndOtherLettererAreForbidden()
    {
        await Open(_producerId, _lettererId);
        var copyId = _page.ActiveTranslationLayer("en").Single().ElementId;

        // Quyết định 15: Người khác (Letterer khác) bị cấm (403)
        (await Upsert(_otherLettererId, copyId, "Hey")).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        // Quyết định 15: Producer ghi bóng dịch cũng bị cấm (403)
        (await Upsert(_producerId, null, "BOOM")).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        // Chỉ người đang được giao (_lettererId) ghi được
        var mine = await Upsert(_lettererId, copyId, "Hello", expected: 1);
        mine.IsSuccess.Should().BeTrue(mine.ErrorMessage);
        mine.Value!.Text.Should().Be("Hello");

        (await Upsert(_lettererId, copyId, "Stale", expected: 1)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    private Task<Result<bool>> AssignPages(Guid by, Guid? assignee, params Guid[] pageIds) =>
        new AssignEditionPagesCommandHandler(_db).Handle(
            new AssignEditionPagesCommand(_chapter.Id, "en", pageIds, assignee, by), default);

    [Fact]
    public async Task AssignPages_MovesPageToOtherLetterer_OnlyNewTranslatorWrites_AndBothNotified()
    {
        await Open(_producerId, _lettererId);
        _db.Notifications.RemoveRange(_db.Notifications);
        _db.SaveChanges();

        (await AssignPages(_producerId, _otherLettererId, _page.Id)).IsSuccess.Should().BeTrue();

        (await Upsert(_lettererId, _balloonId, "Hi")).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await Upsert(_otherLettererId, _balloonId, "Hi")).IsSuccess.Should().BeTrue();
        _db.Notifications.Should().ContainSingle(n => n.UserId == _otherLettererId && n.Type == NotificationType.AssignmentAssigned);
        _db.Notifications.Should().ContainSingle(n => n.UserId == _lettererId && n.Type == NotificationType.AssignmentUnassigned);

        var pages = await new GetEditionPagesQueryHandler(_db, _pages.Object)
            .Handle(new GetEditionPagesQuery(_chapter.Id, "en", _producerId), default);
        pages.Value!.Single().AssigneeUserId.Should().Be(_otherLettererId);
        pages.Value!.Single().IsLeadAssignee.Should().BeFalse();

        var otherTasks = await new GetMyEditionTasksQueryHandler(_db).Handle(new GetMyEditionTasksQuery(_otherLettererId), default);
        otherTasks.Value!.Single().IsLead.Should().BeFalse();
        otherTasks.Value!.Single().MyPageNumbers.Should().Equal(1);
        var leadTasks = await new GetMyEditionTasksQueryHandler(_db).Handle(new GetMyEditionTasksQuery(_lettererId), default);
        leadTasks.Value!.Single().IsLead.Should().BeTrue();
        leadTasks.Value!.Single().MyPageNumbers.Should().BeEmpty();
    }

    [Fact]
    public async Task AssignPages_NullReturnsPageToLead()
    {
        await Open(_producerId, _lettererId);
        await AssignPages(_producerId, _otherLettererId, _page.Id);

        (await AssignPages(_producerId, null, _page.Id)).IsSuccess.Should().BeTrue();

        (await Upsert(_lettererId, _balloonId, "Hi")).IsSuccess.Should().BeTrue();
        (await Upsert(_otherLettererId, _balloonId, "Hey")).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task AssignPages_SubmittedPage_IsConflict_AndNothingChanges()
    {
        await Open(_producerId, _lettererId);
        var edition = _db.ChapterEditions.Single(e => e.ChapterId == _chapter.Id && e.LanguageCode == "en");
        _db.PageTranslationReviews.Add(PageTranslationReview.Create(
            edition.Id, _chapter.Id, _page.Id, "en", PageTranslationStatus.Submitted));
        _db.SaveChanges();

        var result = await AssignPages(_producerId, _otherLettererId, _page.Id);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _db.PageTranslationReviews.Single().AssigneeUserId.Should().BeNull();
    }

    [Fact]
    public async Task AssignPages_ByNonProducer_IsForbidden_AndNonLettererIsRejected()
    {
        await Open(_producerId, _lettererId);

        (await AssignPages(_lettererId, _otherLettererId, _page.Id)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await AssignPages(_producerId, _editorId, _page.Id)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task VirtualLayer_IdIsStable_AndUpsertBySourceId_WritesOneBalloonPerSource()
    {
        await Open(_producerId, _lettererId);
        var late = Page.CreateNew(_chapter.Id, 2, default, 1200, 1800, 300);
        late.AddElement("SPEECH_BALLOON", 40, 40, 180, 90, 1, _producerId, content: "Trang thêm sau");
        var sourceId = late.Elements.Keys.Single();
        _db.Pages.Add(late);
        _db.SaveChanges();
        _pages.Setup(p => p.GetAsync(late.Id, It.IsAny<CancellationToken>())).ReturnsAsync(late);

        var query = new GetTranslationWorkspaceQueryHandler(_db, _pages.Object);
        var first = await query.Handle(new GetTranslationWorkspaceQuery(_chapter.Id, "en", _lettererId), default);
        var second = await query.Handle(new GetTranslationWorkspaceQuery(_chapter.Id, "en", _lettererId), default);
        var virtualId = first.Value!.Pages.Single(p => p.PageId == late.Id).Elements.Single().ElementId;
        second.Value!.Pages.Single(p => p.PageId == late.Id).Elements.Single().ElementId.Should().Be(virtualId);
        virtualId.Should().Be(sourceId);
        late.TranslationLayers.Should().NotContainKey("en", "query không được rẽ nhánh lớp dịch");

        var handler = new UpsertTranslationElementCommandHandler(_db, _pages.Object);
        UpsertTranslationElementCommand Write(string text) => new(
            late.Id, "en", virtualId, "SPEECH_BALLOON", 40, 40, 180, 90, 0, 1, text, null, null, null, _lettererId);

        (await handler.Handle(Write("Added later"), default)).IsSuccess.Should().BeTrue();
        (await handler.Handle(Write("Added later, edited"), default)).IsSuccess.Should().BeTrue();

        var layer = late.ActiveTranslationLayer("en");
        layer.Should().ContainSingle("ghi hai lần bằng khoá lớp ảo không được sinh bóng trùng");
        layer.Single().SourceElementId.Should().Be(sourceId);
        layer.Single().Content.Should().Be("Added later, edited");
    }

    [Fact]
    public async Task Reassign_ChangesAssignee_NewAssigneeCanWrite_OldAssigneeForbidden_AndNotifiesBoth()
    {
        await Open(_producerId, _lettererId);
        var copyId = _page.ActiveTranslationLayer("en").Single().ElementId;

        // Đổi người làm sang _otherLettererId
        var reassignCmd = new AssignEditionCommand(_chapter.Id, "en", _otherLettererId, _producerId);
        var reassignRes = await new AssignEditionCommandHandler(_db).Handle(reassignCmd, default);
        reassignRes.IsSuccess.Should().BeTrue();
        reassignRes.Value!.AssigneeUserId.Should().Be(_otherLettererId);

        // Thông báo cho cả người mới (AssignmentAssigned) và người cũ (AssignmentUnassigned)
        _db.Notifications.Should().Contain(n => n.UserId == _otherLettererId && n.Type == NotificationType.AssignmentAssigned);
        _db.Notifications.Should().Contain(n => n.UserId == _lettererId && n.Type == NotificationType.AssignmentUnassigned);

        // Người mới ghi được
        var newWrite = await Upsert(_otherLettererId, copyId, "Bonjour");
        newWrite.IsSuccess.Should().BeTrue(newWrite.ErrorMessage);

        // Người cũ bị 403 Forbidden
        var oldWrite = await Upsert(_lettererId, copyId, "Fail");
        oldWrite.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task Submit_ThenAssigneeCannotReviewOwnEdition_BR06()
    {
        await Open(_producerId, _lettererId);
        var copyId = _page.ActiveTranslationLayer("en").Single().ElementId;

        var missing = await new SubmitEditionTranslationCommandHandler(_db, _pages.Object)
            .Handle(new SubmitEditionTranslationCommand(_chapter.Id, "en", _lettererId), default);
        missing.ErrorMessage.Should().Contain("Chưa đủ bản dịch");

        await Upsert(_lettererId, copyId, "Hi");
        var submitted = await new SubmitEditionTranslationCommandHandler(_db, _pages.Object)
            .Handle(new SubmitEditionTranslationCommand(_chapter.Id, "en", _lettererId), default);
        submitted.IsSuccess.Should().BeTrue(submitted.ErrorMessage);
        submitted.Value!.Status.Should().Be(EditionStatus.InReview);

        var review = await new ReviewEditionCommandHandler(_db)
            .Handle(new ReviewEditionCommand(_chapter.Id, "en", _lettererId, ReviewEditionAction.Approve), default);
        review.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        var back = await new ReviewEditionCommandHandler(_db)
            .Handle(new ReviewEditionCommand(_chapter.Id, "en", _editorId, ReviewEditionAction.RequestChange, "Sai giọng"), default);
        back.IsSuccess.Should().BeTrue(back.ErrorMessage);
        back.Value!.Status.Should().Be(EditionStatus.Draft);
        back.Value.LastReviewComment.Should().Be("Sai giọng");
    }
}

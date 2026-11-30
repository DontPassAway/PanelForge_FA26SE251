using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.CanvasElements.Commands.RemoveElement;
using PanelForge.Application.Features.CanvasElements.Commands.UpdateElementText;
using PanelForge.Application.Features.CanvasElements.Common;
using PanelForge.Application.Features.Chapters.Commands.ApproveChapter;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.Chapters.Queries.GetEditionPages;
using PanelForge.Domain.Common;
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
/// TASK-10.6: Kiểm thử duyệt cuốn chiếu theo từng trang: Letterer nộp trang, Editor duyệt trang, Producer duyệt Edition.
/// Kiểm thử các mã phản hồi 200, 403, 409 theo AC #1 -> #6.
/// </summary>
public class PageTranslationReviewTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IPageRepository> _pages = new();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly Guid _lettererId = Guid.NewGuid();
    private readonly Guid _otherLettererId = Guid.NewGuid();
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;
    private readonly Page _page1;
    private readonly Page _page2;
    private readonly ChapterEdition _edition;
    private readonly PipelineStage _stage;

    public PageTranslationReviewTests()
    {
        var studio = StudioWorkspace.Create("Studio Translation", _producerId);
        _db.StudioWorkspaces.Add(studio);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(studio.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(studio.Id, _editorId, WorkspaceRole.Editor),
            WorkspaceMember.Create(studio.Id, _lettererId, WorkspaceRole.Letterer),
            WorkspaceMember.Create(studio.Id, _otherLettererId, WorkspaceRole.Letterer));

        _series = DomainSeries.Create(studio.Id, "Rolling Translation Manga", ReadingDirection.RightToLeft, genre: "Fantasy");
        _series.SetLanguages("vi", ["vi", "en"]);
        _db.Series.Add(_series);
        _db.SeriesMembers.AddRange(
            SeriesMember.Create(_series.Id, _lettererId, WorkspaceRole.Letterer),
            SeriesMember.Create(_series.Id, _otherLettererId, WorkspaceRole.Letterer),
            SeriesMember.Create(_series.Id, _editorId, WorkspaceRole.Editor));

        // Chapter đang InProduction (chưa duyệt Gate 3 của toàn chương)
        _chapter = Chapter.Create(_series.Id, 1, "Chương 1").InProduction();
        _db.Chapters.Add(_chapter);

        // Tạo 2 trang cho chương
        _page1 = Page.CreateNew(_chapter.Id, 1, default, 1200, 1800, 300);
        _page1.AddElement("SPEECH_BALLOON", 50, 50, 200, 100, 1, _producerId, content: "Xin chào");
        _page1.BranchTranslationLayer("en", _producerId);
        _db.Pages.Add(_page1);

        _page2 = Page.CreateNew(_chapter.Id, 2, default, 1200, 1800, 300);
        _page2.AddElement("SPEECH_BALLOON", 60, 60, 200, 100, 1, _producerId, content: "Tạm biệt");
        _page2.BranchTranslationLayer("en", _producerId);
        _db.Pages.Add(_page2);

        // Pipeline stage
        var pipeline = PipelineDefinition.Create(studio.Id, "Standard", seriesId: _series.Id);
        _stage = pipeline.AddStage("Lettering", "lettering", 1, "#6B7280", WorkspaceRole.Letterer, isApprovalGate: true);
        _db.PipelineDefinitions.Add(pipeline);
        _db.PipelineStages.Add(_stage);

        _pages.Setup(p => p.GetAsync(_page1.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_page1);
        _pages.Setup(p => p.GetAsync(_page2.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_page2);

        // Tạo ấn bản EN đã mở và giao cho _lettererId
        _edition = ChapterEdition.Create(_chapter.Id, "en", EditionStatus.Draft);
        _edition.Open(_lettererId, null, _producerId);
        _db.ChapterEditions.Add(_edition);

        _db.SaveChanges();
    }

    private void MarkPageGate2Approved(Guid pageId)
    {
        var assignment = Assignment.Create(
            _series.Id, _chapter.Id, WorkflowEntityType.Page, pageId,
            _stage.Id, _lettererId, WorkspaceRole.Letterer, "Lettering");
        assignment.MarkApproved();
        _db.Assignments.Add(assignment);
        _db.SaveChanges();
    }

    private void SetPageTranslation(Page page, string text)
    {
        var el = page.ActiveTranslationLayer("en").First();
        page.UpsertTranslationElement("en", el.ElementId, el.ElementType, el.X, el.Y, el.Width, el.Height, el.Rotation, el.ZIndex, text, el.Style, el.OverflowAckReason, _lettererId);
    }

    #region AC #1: Rolling Gate 2

    [Fact]
    public async Task SubmitPage_WhenPageNotGate2Approved_ReturnsConflict_409()
    {
        // Trang 1 chưa qua Gate 2 ở bản gốc
        SetPageTranslation(_page1, "Hello");

        var handler = new SubmitPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("Gate 2");
    }

    [Fact]
    public async Task SubmitPage_WhenPagePassedGate2AndChapterInProduction_ReturnsSuccess_200()
    {
        // AC #1: Trang qua Gate 2 bản gốc dịch và nộp được khi chương gốc chưa duyệt
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        var handler = new SubmitPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(PageTranslationStatus.Submitted);
        result.Value.SubmittedByUserId.Should().Be(_lettererId);

        // Edition Draft -> InReview khi trang đầu được nộp
        _edition.Status.Should().Be(EditionStatus.InReview);
    }

    [Fact]
    public async Task SubmitPage_ByNonAssignee_ReturnsForbidden_403()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        var handler = new SubmitPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _otherLettererId), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    #endregion

    #region AC #2: Validation on Submit

    [Fact]
    public async Task SubmitPage_WhenBalloonPending_ReturnsConflict_409()
    {
        MarkPageGate2Approved(_page1.Id);
        // Chưa điền chữ dịch (content rỗng)
        SetPageTranslation(_page1, "   ");

        var handler = new SubmitPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("chưa có bản dịch");
    }

    [Fact]
    public async Task SubmitPage_WhenSourceChangedOrStale_ReturnsConflict_409()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        // Gốc thay đổi nội dung -> bóng dịch bị Stale
        var sourceBalloonId = _page1.Elements.Keys.First();
        _page1.UpdateElementText(sourceBalloonId, "Xin chào bạn mới", _producerId, null, null, "Xin chào bạn mới");

        var handler = new SubmitPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("Stale");
    }

    [Fact]
    public async Task SubmitPage_WhenHardOverflow_ReturnsConflict_409()
    {
        MarkPageGate2Approved(_page1.Id);
        // Đặt nội dung dài vượt quá dung lượng bóng (200x100 chứa tối đa ~100 ký tự)
        var longText = new string('A', 300);
        SetPageTranslation(_page1, longText);

        var handler = new SubmitPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("tràn chữ cứng");
    }

    #endregion

    #region AC #3: Editor Review & 4-Eyes Rule

    [Fact]
    public async Task ReviewPage_WhenEditorIsSubmitter_ReturnsForbidden_403()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        // Submit trang
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        // Editor tự duyệt trang do mình nộp (hoặc nếu editor là letterer)
        var handler = new ReviewPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId, PageTranslationReviewAction.Approve), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        result.ErrorMessage.Should().Contain("BR-06");
    }

    [Fact]
    public async Task ReviewPage_ReworkRequired_WithoutNote_ReturnsValidation_400()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        var handler = new ReviewPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.ReworkRequired, "   "), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        result.ErrorMessage.Should().Contain("nhận xét");
    }

    [Fact]
    public async Task ReviewPage_Approve_ReturnsSuccess_200()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        var handler = new ReviewPageTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve, "Dịch tốt"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(PageTranslationStatus.Approved);
        result.Value.ReviewedByUserId.Should().Be(_editorId);
    }

    [Fact]
    public async Task RecallPage_WhenSubmitted_ReturnsInProgress_200()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        var recallHandler = new RecallPageTranslationCommandHandler(_db);
        var result = await recallHandler.Handle(
            new RecallPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(PageTranslationStatus.InProgress);
    }

    #endregion

    #region AC #4: Producer Approve Edition

    [Fact]
    public async Task ApproveEdition_WhenPagesNotAllApproved_ReturnsConflict_409()
    {
        // Cả chương gốc đã ChapterApproved
        _chapter.Approve();
        _db.SaveChanges();

        // Chỉ mới duyệt trang 1, trang 2 chưa duyệt
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);
        await new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);

        _edition.ReviewApprove();
        _db.SaveChanges();

        var handler = new ApproveEditionCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(new ApproveEditionCommand(_chapter.Id, "en", _producerId), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("chưa được duyệt");
    }

    [Fact]
    public async Task ApproveEdition_WhenChapterNotChapterApproved_ReturnsConflict_409()
    {
        // Chương gốc vẫn InProduction
        _chapter.Status.Should().Be(ChapterStatus.InProduction);

        var handler = new ApproveEditionCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(new ApproveEditionCommand(_chapter.Id, "en", _producerId), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("ChapterApproved");
    }

    [Fact]
    public async Task ApproveEdition_When100PercentPagesApprovedAndChapterApproved_ReturnsSuccess_200()
    {
        _chapter.Approve();
        _db.SaveChanges();

        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);
        await new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);

        MarkPageGate2Approved(_page2.Id);
        SetPageTranslation(_page2, "Goodbye");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page2.Id, _lettererId), default);
        await new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page2.Id, _editorId, PageTranslationReviewAction.Approve), default);

        _db.SaveChanges();

        var handler = new ApproveEditionCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(new ApproveEditionCommand(_chapter.Id, "en", _producerId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(EditionStatus.Approved);
        result.Value.CurrentSnapshotId.Should().NotBeNull();
    }

    #endregion

    #region AC #5: Source Changed Invalidates Approved

    [Fact]
    public async Task UpdateElementText_WhenPageApproved_InvalidatesApprovedStatus_409()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");
        await new SubmitPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new SubmitPageTranslationCommand(_chapter.Id, "en", _page1.Id, _lettererId), default);
        await new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(
            new ReviewPageTranslationCommand(_chapter.Id, "en", _page1.Id, _editorId, PageTranslationReviewAction.Approve), default);

        // Trang 1 đang Approved
        var review = _db.PageTranslationReviews.First(r => r.PageId == _page1.Id && r.EditionId == _edition.Id);
        review.Status.Should().Be(PageTranslationStatus.Approved);

        // Nguồn gốc thay đổi chữ
        var sourceId = _page1.Elements.Keys.First();
        var updateHandler = new UpdateElementTextCommandHandler(_pages.Object, _db);
        await updateHandler.Handle(new UpdateElementTextCommand(_page1.Id, sourceId, "Chữ mới sửa", null, _producerId), default);

        // Trang Approved bị mất trạng thái Approved -> chuyển sang ReworkRequired
        review = _db.PageTranslationReviews.First(r => r.PageId == _page1.Id && r.EditionId == _edition.Id);
        review.Status.Should().Be(PageTranslationStatus.ReworkRequired);
    }

    #endregion

    #region AC #6: Get Pages Status

    [Fact]
    public async Task GetEditionPages_ReturnsPerStatusList()
    {
        MarkPageGate2Approved(_page1.Id);
        SetPageTranslation(_page1, "Hello");

        var handler = new GetEditionPagesQueryHandler(_db, _pages.Object);
        var result = await handler.Handle(new GetEditionPagesQuery(_chapter.Id, "en", _lettererId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().HaveCount(2);

        var p1 = result.Value.First(p => p.PageNumber == 1);
        p1.IsGate2Approved.Should().BeTrue();
        p1.TranslatedBalloons.Should().Be(1);
        p1.TotalBalloons.Should().Be(1);

        var p2 = result.Value.First(p => p.PageNumber == 2);
        p2.IsGate2Approved.Should().BeFalse();
        p2.TranslatedBalloons.Should().Be(0);
        p2.Status.Should().Be(PageTranslationStatus.NotStarted);
    }

    #endregion
}

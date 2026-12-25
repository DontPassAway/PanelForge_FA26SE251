using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.Chapters.Models;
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

/// <summary>
/// IMP-8.5 (TASK-16.13): Editor yêu cầu sửa ấn bản dịch theo từng bóng, mỗi bóng một nhận xét;
/// màn dịch thấy bóng cần sửa; nộp lại trang thì yêu cầu được đánh dấu đã xử lý (giữ lịch sử).
/// TASK-16.8: nghiệm thu ấn bản không còn đòi chương ChapterApproved.
/// </summary>
public class EditionBalloonChangeRequestTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IPageRepository> _pages = new();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _editorId;
    private readonly Guid _lettererId = Guid.NewGuid();
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;
    private readonly Page _page1;
    private readonly Page _page2;
    private readonly ChapterEdition _edition;
    private readonly PipelineStage _pencilStage;
    private readonly PipelineStage _letterStage;

    public EditionBalloonChangeRequestTests()
    {
        var editor = User.Create("balloon-editor@panelforge.local", "Balloon Editor");
        _editorId = editor.Id;
        _db.Users.Add(editor);

        var studio = StudioWorkspace.Create("Studio Balloon", _producerId);
        _db.StudioWorkspaces.Add(studio);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(studio.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(studio.Id, _editorId, WorkspaceRole.Editor),
            WorkspaceMember.Create(studio.Id, _lettererId, WorkspaceRole.Letterer));

        _series = DomainSeries.Create(studio.Id, "Balloon Manga", ReadingDirection.RightToLeft, genre: "Fantasy");
        _series.SetLanguages("vi", ["vi", "en"]);
        _db.Series.Add(_series);
        _db.SeriesMembers.AddRange(
            SeriesMember.Create(_series.Id, _lettererId, WorkspaceRole.Letterer),
            SeriesMember.Create(_series.Id, _editorId, WorkspaceRole.Editor));

        // Chương gốc còn InProduction: bản dịch mở theo từng trang.
        _chapter = Chapter.Create(_series.Id, 1, "Chương 1").InProduction();
        _db.Chapters.Add(_chapter);

        _page1 = Page.CreateNew(_chapter.Id, 1, default, 1200, 1800, 300);
        _page1.AddElement("SPEECH_BALLOON", 50, 50, 200, 100, 1, _producerId, content: "Xin chào");
        _page1.BranchTranslationLayer("en", _producerId);
        _db.Pages.Add(_page1);

        _page2 = Page.CreateNew(_chapter.Id, 2, default, 1200, 1800, 300);
        _page2.AddElement("SPEECH_BALLOON", 60, 60, 200, 100, 1, _producerId, content: "Tạm biệt");
        _page2.BranchTranslationLayer("en", _producerId);
        _db.Pages.Add(_page2);

        var pipeline = PipelineDefinition.Create(studio.Id, "Standard", seriesId: _series.Id);
        _pencilStage = pipeline.AddStage("Pencil", "pencil", 1, "#3B82F6", WorkspaceRole.Artist, isApprovalGate: true);
        _letterStage = pipeline.AddStage("Lettering", "lettering", 2, "#6B7280", WorkspaceRole.Letterer, isApprovalGate: true);
        _db.PipelineDefinitions.Add(pipeline);
        _db.PipelineStages.AddRange(_pencilStage, _letterStage);
        _series.SetPipelineDefinition(pipeline.Id);
        AddTranslationReadyTasks(_page1.Id);
        AddTranslationReadyTasks(_page2.Id);

        _pages.Setup(p => p.GetAsync(_page1.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_page1);
        _pages.Setup(p => p.GetAsync(_page2.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_page2);
        _pages.Setup(p => p.GetStreamVersionAsync(_page1.Id, It.IsAny<CancellationToken>())).ReturnsAsync(4);
        _pages.Setup(p => p.GetStreamVersionAsync(_page2.Id, It.IsAny<CancellationToken>())).ReturnsAsync(4);
        _pages.Setup(p => p.GetAtVersionAsync(_page1.Id, 4, It.IsAny<CancellationToken>())).ReturnsAsync(_page1);
        _pages.Setup(p => p.GetAtVersionAsync(_page2.Id, 4, It.IsAny<CancellationToken>())).ReturnsAsync(_page2);
        _pages.Setup(p => p.SaveAsync(It.IsAny<Page>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        _edition = ChapterEdition.Create(_chapter.Id, "en", EditionStatus.Draft);
        _edition.Open(_lettererId, null, _producerId);
        _db.ChapterEditions.Add(_edition);
        _db.SaveChanges();
    }

    private void AddTranslationReadyTasks(Guid pageId)
    {
        StageTask Submit(PipelineStage stage)
        {
            var task = StageTask.Create(_series.Id, _chapter.Id, stage.Id, pageId);
            var role = stage.AllowedRole!.Value;
            var lot = StageTaskLot.Create(_series.Id, _chapter.Id, stage.Id,
                role == WorkspaceRole.Letterer ? _lettererId : Guid.NewGuid(), role, _producerId, null, null);
            _db.StageTaskLots.Add(lot);
            task.AssignTo(lot.Id, true);
            task.Start(true);
            task.Submit(Guid.NewGuid(), isApprovalGate: true);
            _db.StageTasks.Add(task);
            return task;
        }

        var pencil = Submit(_pencilStage);
        pencil.OpenReview(_editorId);
        pencil.Approve();
        var letter = Submit(_letterStage);
        letter.OpenReview(_editorId);
        letter.Approve();
    }

    private async Task SubmitTranslatedPage(Page page, string text = "Hello")
    {
        var el = page.ActiveTranslationLayer("en").First();
        page.UpsertTranslationElement("en", el.ElementId, el.ElementType, el.X, el.Y, el.Width, el.Height, el.Rotation,
            el.ZIndex, text, el.Style, el.OverflowAckReason, _lettererId);
        var submitted = await new SubmitPageTranslationCommandHandler(_db, _pages.Object)
            .Handle(new SubmitPageTranslationCommand(_chapter.Id, "en", page.Id, _lettererId), default);
        submitted.IsSuccess.Should().BeTrue(submitted.ErrorMessage);
    }

    private Guid LayerBalloon(Page page) => page.ActiveTranslationLayer("en").Single().ElementId;

    private Task<Result<ChapterEditionDto>> RequestChange(string? comment, params EditionBalloonRequestItem[] balloons) =>
        new ReviewEditionCommandHandler(_db, _pages.Object).Handle(new ReviewEditionCommand(
            _chapter.Id, "en", _editorId, ReviewEditionAction.RequestChange, comment, balloons), default);

    public static TheoryData<string> InvalidItems => new() { "none", "noComment", "bothIds", "noIds", "duplicate" };

    [Theory]
    [MemberData(nameof(InvalidItems))]
    public async Task RequestChange_InvalidBalloonPicks_Returns400(string kind)
    {
        await SubmitTranslatedPage(_page1);
        var id = LayerBalloon(_page1);
        var source = _page1.Elements.Keys.Single();
        EditionBalloonRequestItem[] items = kind switch
        {
            "none" => [],
            "noComment" => [new(_page1.Id, id, null, "  ")],
            "bothIds" => [new(_page1.Id, id, source, "Sai giọng")],
            "noIds" => [new(_page1.Id, null, null, "Sai giọng")],
            _ => [new(_page1.Id, id, null, "Sai giọng"), new(_page1.Id, id, null, "Lặp")],
        };

        var result = await RequestChange("Nhận xét chung", items);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation, result.ErrorMessage);
        _db.EditionBalloonChangeRequests.Should().BeEmpty();
        _edition.Status.Should().Be(EditionStatus.InReview);
    }

    [Fact]
    public async Task RequestChange_BalloonNotOnThatPageOrEdition_Returns400()
    {
        await SubmitTranslatedPage(_page1);
        await SubmitTranslatedPage(_page2);

        (await RequestChange(null, new EditionBalloonRequestItem(_page1.Id, LayerBalloon(_page2), null, "Sai")))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation, "bóng của trang 2 không thuộc trang 1");
        (await RequestChange(null, new EditionBalloonRequestItem(Guid.NewGuid(), LayerBalloon(_page1), null, "Sai")))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation, "trang không thuộc chương");
        (await RequestChange(null, new EditionBalloonRequestItem(_page1.Id, null, _page1.Elements.Keys.Single(), "Sai")))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation, "bóng gốc đã có bản dịch thì chọn bóng bản dịch");
    }

    [Fact]
    public async Task RequestChange_OnPageNotSubmitted_Returns409()
    {
        await SubmitTranslatedPage(_page1);

        var result = await RequestChange(null, new EditionBalloonRequestItem(_page2.Id, LayerBalloon(_page2), null, "Sai"));

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task RequestChange_StoresOneRowPerBalloon_ReturnsOnlyFlaggedPage()
    {
        await SubmitTranslatedPage(_page1);
        await SubmitTranslatedPage(_page2);
        // Bóng gốc thêm sau khi rẽ nhánh: người dịch bỏ sót, chưa có bóng bản dịch.
        _page1.AddElement("SPEECH_BALLOON", 300, 300, 200, 100, 2, _producerId, content: "Cẩn thận!");
        var missed = _page1.Elements.Keys.Single(k => _page1.ActiveTranslationLayer("en").All(e => e.SourceElementId != k));

        var result = await RequestChange("Xem lại xưng hô cả chương",
            new EditionBalloonRequestItem(_page1.Id, LayerBalloon(_page1), null, "Ngắn hơn"),
            new EditionBalloonRequestItem(_page1.Id, null, missed, "Thiếu câu này"));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Status.Should().Be(EditionStatus.Draft);
        result.Value.LastReviewComment.Should().Be("Xem lại xưng hô cả chương");

        var rows = _db.EditionBalloonChangeRequests.OrderBy(r => r.Comment).ToList();
        rows.Should().HaveCount(2).And.OnlyContain(r => r.EditionId == _edition.Id && r.PageId == _page1.Id
            && r.RequestedByUserId == _editorId && r.ResolvedAt == null && r.LanguageCode == "en");
        rows.Single(r => r.SourceElementId == missed).ElementId.Should().BeNull();
        rows.Single(r => r.ElementId == LayerBalloon(_page1)).Comment.Should().Be("Ngắn hơn");

        _db.PageTranslationReviews.Single(r => r.PageId == _page1.Id).Status.Should().Be(PageTranslationStatus.ReworkRequired);
        _db.PageTranslationReviews.Single(r => r.PageId == _page2.Id).Status
            .Should().Be(PageTranslationStatus.Submitted, "trang không có bóng bị chỉ ra vẫn chờ duyệt");
    }

    private Task<Result<PageTranslationReviewDto>> ReworkPage(Guid pageId, string? note, params EditionBalloonRequestItem[] balloons) =>
        new ReviewPageTranslationCommandHandler(_db, _pages.Object).Handle(new ReviewPageTranslationCommand(
            _chapter.Id, "en", pageId, _editorId, PageTranslationReviewAction.ReworkRequired, note, balloons), default);

    [Fact]
    public async Task ReworkPage_WithoutBalloonsOrWithBalloonOfAnotherPage_Returns400()
    {
        await SubmitTranslatedPage(_page1);
        await SubmitTranslatedPage(_page2);

        (await ReworkPage(_page1.Id, "Sai nhiều chỗ")).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await ReworkPage(_page1.Id, null, new EditionBalloonRequestItem(_page2.Id, LayerBalloon(_page2), null, "Sai")))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation, "trang thẩm định chỉ nhận bóng của chính nó");
        _db.EditionBalloonChangeRequests.Should().BeEmpty();
        _db.PageTranslationReviews.Single(r => r.PageId == _page1.Id).Status.Should().Be(PageTranslationStatus.Submitted);
    }

    [Fact]
    public async Task ReworkPage_StoresBalloons_PageNoteFromComments_EditionStaysInReview()
    {
        await SubmitTranslatedPage(_page1);
        await SubmitTranslatedPage(_page2);

        var result = await ReworkPage(_page1.Id, null, new EditionBalloonRequestItem(_page1.Id, LayerBalloon(_page1), null, "Ngắn hơn"));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Status.Should().Be(PageTranslationStatus.ReworkRequired);
        result.Value.ReviewNote.Should().Be("Ngắn hơn");
        _db.EditionBalloonChangeRequests.Single().ElementId.Should().Be(LayerBalloon(_page1));
        _edition.Status.Should().Be(EditionStatus.InReview, "trang 2 vẫn được thẩm định tiếp");
    }

    [Fact]
    public async Task Workspace_ShowsOpenRequests_UntilPageIsResubmitted()
    {
        await SubmitTranslatedPage(_page1);
        var balloon = LayerBalloon(_page1);
        (await RequestChange(null, new EditionBalloonRequestItem(_page1.Id, balloon, null, "Ngắn hơn")))
            .IsSuccess.Should().BeTrue();
        _db.ChangeTracker.Clear();

        var workspace = new GetTranslationWorkspaceQueryHandler(_db, _pages.Object);
        var before = await workspace.Handle(new GetTranslationWorkspaceQuery(_chapter.Id, "en", _lettererId), default);
        before.IsSuccess.Should().BeTrue(before.ErrorMessage);
        var flagged = before.Value!.Pages.Single(p => p.PageId == _page1.Id).BalloonRequests!.Single();
        flagged.ElementId.Should().Be(balloon);
        flagged.SourceElementId.Should().BeNull();
        flagged.Comment.Should().Be("Ngắn hơn");
        flagged.RequestedByName.Should().Be("Balloon Editor");
        before.Value.Pages.Single(p => p.PageId == _page2.Id).BalloonRequests.Should().BeEmpty();

        await SubmitTranslatedPage(_page1, "Hi");

        var row = _db.EditionBalloonChangeRequests.Single();
        row.ResolvedAt.Should().NotBeNull("nộp lại trang = đã xử lý, hàng vẫn giữ để còn lịch sử");
        row.ResolvedByUserId.Should().Be(_lettererId);
        var after = await workspace.Handle(new GetTranslationWorkspaceQuery(_chapter.Id, "en", _lettererId), default);
        after.Value!.Pages.Single(p => p.PageId == _page1.Id).BalloonRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task ApproveEdition_WhenAllPagesApproved_DoesNotRequireChapterApproved()
    {
        await SubmitTranslatedPage(_page1);
        await SubmitTranslatedPage(_page2);
        (await new ReviewEditionCommandHandler(_db, _pages.Object).Handle(new ReviewEditionCommand(
            _chapter.Id, "en", _editorId, ReviewEditionAction.Approve), default)).IsSuccess.Should().BeTrue();
        _edition.Status.Should().Be(EditionStatus.EditorApproved);
        _chapter.Status.Should().NotBe(ChapterStatus.ChapterApproved);

        var result = await new ApproveEditionCommandHandler(_db, _pages.Object)
            .Handle(new ApproveEditionCommand(_chapter.Id, "en", _producerId), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Status.Should().Be(EditionStatus.Approved);
    }
}

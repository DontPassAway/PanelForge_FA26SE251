using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Commands.ApproveChapter;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.Publisher.Monetization;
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

public class ChapterEditionTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IPageRepository> _pages = new();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly Guid _lettererId = Guid.NewGuid();
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;
    private readonly Page _page;

    public ChapterEditionTests()
    {
        var studio = StudioWorkspace.Create("Studio Moon", _producerId);
        _db.StudioWorkspaces.Add(studio);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(studio.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(studio.Id, _editorId, WorkspaceRole.Editor),
            WorkspaceMember.Create(studio.Id, _lettererId, WorkspaceRole.Letterer));

        _series = DomainSeries.Create(studio.Id, "Moon Blade", ReadingDirection.RightToLeft, genre: "Fantasy");
        _series.SetLanguages("vi", ["vi", "en"]);
        _db.Series.Add(_series);

        _chapter = Chapter.Create(_series.Id, 1, "Khởi đầu").InProduction();
        _db.Chapters.Add(_chapter);

        _page = Page.CreateNew(_chapter.Id, 1, default, 1200, 1800, 300);
        _db.Pages.Add(_page);

        // Add an edition
        var enEdition = ChapterEdition.Create(_chapter.Id, "en", EditionStatus.Draft);
        _db.ChapterEditions.Add(enEdition);

        _db.SaveChanges();
    }

    [Fact]
    public async Task Submit_WhenChapterNotApproved_ReturnsConflict()
    {
        var handler = new SubmitEditionTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(new SubmitEditionTranslationCommand(_chapter.Id, "en", _lettererId), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("ChapterApproved");
    }

    [Fact]
    public async Task Submit_WhenUntranslatedElementsExist_ReturnsConflict()
    {
        // Approve chapter first
        await new ApproveChapterCommandHandler(_db, _pages.Object).Handle(new ApproveChapterCommand(_chapter.Id, _producerId), default);

        // Add a text element to page, then Producer opens the EN edition (branch layer, assign letterer)
        var page = Page.CreateNew(_chapter.Id, 1, default, 1200, 1800, 300);
        page.AddElement(Page.TextElementTypes.First(), 50, 50, 200, 100, 1, _producerId, content: "Xin chào");
        page.BranchTranslationLayer("en", _producerId);
        _pages.Setup(p => p.GetAsync(_page.Id, It.IsAny<CancellationToken>())).ReturnsAsync(page);
        _db.ChapterEditions.First(e => e.ChapterId == _chapter.Id && e.LanguageCode == "en").Open(_lettererId, null, _producerId);
        _db.SaveChanges();

        var handler = new SubmitEditionTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(new SubmitEditionTranslationCommand(_chapter.Id, "en", _lettererId), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("Chưa đủ bản dịch");
    }

    [Fact]
    public async Task Submit_WhenAllElementsTranslated_TransitionsToInReview()
    {
        // Approve chapter
        await new ApproveChapterCommandHandler(_db, _pages.Object).Handle(new ApproveChapterCommand(_chapter.Id, _producerId), default);

        // Add a text element with EN translation
        var page = Page.CreateNew(_chapter.Id, 1, default, 1200, 1800, 300);
        page.AddElement(Page.TextElementTypes.First(), 50, 50, 200, 100, 1, _producerId, content: "Xin chào");
        var elementId = page.Elements.Keys.Single();
        page.UpdateElementTranslation(elementId, "en", "Hello", _lettererId); // bản dịch cũ được chép sang lớp khi rẽ nhánh
        page.BranchTranslationLayer("en", _producerId);
        _pages.Setup(p => p.GetAsync(_page.Id, It.IsAny<CancellationToken>())).ReturnsAsync(page);
        _db.ChapterEditions.First(e => e.ChapterId == _chapter.Id && e.LanguageCode == "en").Open(_lettererId, null, _producerId);
        _db.SaveChanges();

        var handler = new SubmitEditionTranslationCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(new SubmitEditionTranslationCommand(_chapter.Id, "en", _lettererId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(EditionStatus.InReview);
        result.Value.TranslatorUserId.Should().Be(_lettererId);
    }

    [Fact]
    public async Task Review_WhenEditorIsTranslator_ReturnsForbidden_BR06()
    {
        // Set edition to InReview with Editor as Translator
        var edition = _db.ChapterEditions.First(e => e.ChapterId == _chapter.Id && e.LanguageCode == "en");
        edition.SubmitTranslation(_editorId);
        _db.SaveChanges();

        var handler = new ReviewEditionCommandHandler(_db);
        var result = await handler.Handle(new ReviewEditionCommand(_chapter.Id, "en", _editorId, ReviewEditionAction.Approve), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        result.ErrorMessage.Should().Contain("BR-06");
    }

    [Fact]
    public async Task Review_WhenEditorApproves_TransitionsToEditorApproved()
    {
        var edition = _db.ChapterEditions.First(e => e.ChapterId == _chapter.Id && e.LanguageCode == "en");
        edition.SubmitTranslation(_lettererId);
        _db.PageTranslationReviews.Add(PageTranslationReview.Create(
            edition.Id, _chapter.Id, _page.Id, "en", PageTranslationStatus.Submitted));
        _db.SaveChanges();

        var handler = new ReviewEditionCommandHandler(_db);
        var result = await handler.Handle(new ReviewEditionCommand(_chapter.Id, "en", _editorId, ReviewEditionAction.Approve), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(EditionStatus.EditorApproved, "mọi trang đã nộp đều được duyệt");
    }

    [Fact]
    public async Task Review_WhenEditorRequestsChange_TransitionsToDraftAndCreatesChangeRequest()
    {
        var edition = _db.ChapterEditions.First(e => e.ChapterId == _chapter.Id && e.LanguageCode == "en");
        edition.SubmitTranslation(_lettererId);
        var assignment = Assignment.Create(_series.Id, _chapter.Id, WorkflowEntityType.Chapter, _chapter.Id,
            Guid.NewGuid(), _lettererId, WorkspaceRole.Letterer, "Chèn chữ");
        _db.Assignments.Add(assignment);
        _db.SaveChanges();

        var handler = new ReviewEditionCommandHandler(_db);
        var result = await handler.Handle(new ReviewEditionCommand(_chapter.Id, "en", _editorId, ReviewEditionAction.RequestChange, "Dịch sai ngữ cảnh"), default);

        result.IsSuccess.Should().BeTrue();
        _db.ChangeRequests.Single(c => c.LanguageCode == "en").AssignmentId.Should().Be(assignment.Id);
        result.Value.Status.Should().Be(EditionStatus.Draft);

        var cr = _db.ChangeRequests.FirstOrDefault(c => c.ChapterId == _chapter.Id && c.LanguageCode == "en");
        cr.Should().NotBeNull();
        cr!.Description.Should().Contain("Dịch sai ngữ cảnh");
    }

    [Fact]
    public async Task Review_RequestChange_WithoutTranslatorAssignment_ReturnsToDraftWithCommentOnEdition()
    {
        var edition = _db.ChapterEditions.First(e => e.ChapterId == _chapter.Id && e.LanguageCode == "en");
        edition.SubmitTranslation(_lettererId);
        _db.SaveChanges();

        var handler = new ReviewEditionCommandHandler(_db);
        var result = await handler.Handle(new ReviewEditionCommand(_chapter.Id, "en", _editorId, ReviewEditionAction.RequestChange, "Sai"), default);

        // BR-34: ấn bản dịch không gắn việc trên lưới → không tạo ChangeRequest, nhận xét lưu trên ấn bản
        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        edition.Status.Should().Be(EditionStatus.Draft);
        edition.LastReviewComment.Should().Be("Sai");
        _db.ChangeRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task Approve_WhenNotEditorApproved_ReturnsConflict()
    {
        var handler = new ApproveEditionCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(new ApproveEditionCommand(_chapter.Id, "en", _producerId), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task Approve_WhenEditorApproved_CreatesSnapshotAndSetsApproved()
    {
        // Approve chapter first
        await new ApproveChapterCommandHandler(_db, _pages.Object).Handle(new ApproveChapterCommand(_chapter.Id, _producerId), default);

        var edition = _db.ChapterEditions.First(e => e.ChapterId == _chapter.Id && e.LanguageCode == "en");
        edition.SubmitTranslation(_lettererId);
        edition.ReviewApprove();
        _db.PageTranslationReviews.Add(PageTranslationReview.Create(
            edition.Id, _chapter.Id, _page.Id, "en", PageTranslationStatus.Approved));
        _db.SaveChanges();

        var handler = new ApproveEditionCommandHandler(_db, _pages.Object);
        var result = await handler.Handle(new ApproveEditionCommand(_chapter.Id, "en", _producerId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(EditionStatus.Approved);
        result.Value.CurrentSnapshotId.Should().NotBeNull();
    }

    [Fact]
    public async Task Publish_WhenApproved_RequiresChapterHandover()
    {
        var edition = _db.ChapterEditions.First(e => e.ChapterId == _chapter.Id && e.LanguageCode == "en");
        // Mark chapter approved
        await new ApproveChapterCommandHandler(_db, _pages.Object).Handle(new ApproveChapterCommand(_chapter.Id, _producerId), default);
        edition.Approve(Guid.NewGuid(), _producerId);
        edition.SetMonetization(isPaid: false, priceVnd: 0m, freePreviewPages: 0, configuredById: _producerId); // D4
        _db.SaveChanges();

        var handler = new PublishEditionCommandHandler(_db);
        var blocked = await handler.Handle(new PublishEditionCommand(_chapter.Id, "en", _producerId), default);
        blocked.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        blocked.ErrorMessage.Should().Contain("bàn giao");
        edition.Status.Should().Be(EditionStatus.Approved);

        _chapter.HandOff(_producerId);
        await _db.SaveChangesAsync();
        var result = await handler.Handle(new PublishEditionCommand(_chapter.Id, "en", _producerId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(EditionStatus.Published);
    }

    private async Task<ChapterEdition> ApprovedEnEditionAsync()
    {
        var edition = _db.ChapterEditions.First(e => e.ChapterId == _chapter.Id && e.LanguageCode == "en");
        await new ApproveChapterCommandHandler(_db, _pages.Object).Handle(new ApproveChapterCommand(_chapter.Id, _producerId), default);
        edition.Approve(Guid.NewGuid(), _producerId);
        edition.SetMonetization(isPaid: false, priceVnd: 0m, freePreviewPages: 0, configuredById: _producerId);
        _chapter.HandOff(_producerId);
        _db.SaveChanges();
        return edition;
    }

    [Fact]
    public async Task PublishWithInvalidPreview_ReportsPerLanguageBlocker()
    {
        var edition = await ApprovedEnEditionAsync();
        edition.SetMonetization(true, 5000m, 1, _producerId);
        await _db.SaveChangesAsync();

        var manage = (await new GetChapterManageQueryHandler(_db).Handle(new(_chapter.Id), default)).Value!;
        var english = manage.Languages.Single(l => l.Language == "en");
        english.IsMonetizationConfigured.Should().BeTrue();
        english.IsPricingConfigured.Should().BeFalse();
        english.PublishBlockers.Should().Equal("InvalidPreview");

        var result = await new PublishEditionCommandHandler(_db).Handle(new(_chapter.Id, "en", _producerId), default);
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("xem trước");
        edition.Status.Should().Be(EditionStatus.Approved);
    }

    [Fact]
    public async Task Publish_WithFuturePublishAt_SchedulesTranslatedEdition_GAP01()
    {
        var edition = await ApprovedEnEditionAsync();
        var publishAt = DateTime.UtcNow.AddDays(2);

        var result = await new PublishEditionCommandHandler(_db)
            .Handle(new PublishEditionCommand(_chapter.Id, "en", _producerId, publishAt), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.ScheduledPublishAt.Should().BeCloseTo(publishAt, TimeSpan.FromSeconds(1));
        result.Value.PublishedAt.Should().BeNull("ấn bản chưa lên Catalog tới giờ hẹn");
        result.Value.IsOriginal.Should().BeFalse();
        edition.IsScheduledAt(DateTime.UtcNow).Should().BeTrue();
        _db.ChapterReviews.Single(r => r.Action == ChapterReviewAction.PublisherPublished)
            .ScheduledAt.Should().BeCloseTo(publishAt, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Publish_WithPastPublishAt_ReturnsValidation_GAP01()
    {
        var edition = await ApprovedEnEditionAsync();

        var result = await new PublishEditionCommandHandler(_db)
            .Handle(new PublishEditionCommand(_chapter.Id, "en", _producerId, DateTime.UtcNow.AddHours(-1)), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        edition.Status.Should().Be(EditionStatus.Approved);
    }

    [Fact]
    public async Task Unschedule_ScheduledEdition_ReturnsToApproved_GAP01()
    {
        var edition = await ApprovedEnEditionAsync();
        await new PublishEditionCommandHandler(_db)
            .Handle(new PublishEditionCommand(_chapter.Id, "en", _producerId, DateTime.UtcNow.AddDays(1)), default);

        var result = await new UnscheduleEditionCommandHandler(_db)
            .Handle(new UnscheduleEditionCommand(_chapter.Id, "en", _producerId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Status.Should().Be(EditionStatus.Approved);
        result.Value.ScheduledPublishAt.Should().BeNull();
        edition.PublishedAt.Should().BeNull();
        _db.AuditLogs.Should().ContainSingle(a => a.Action == UnscheduleEditionCommandHandler.AuditAction);
    }

    [Fact]
    public async Task Unschedule_LiveEdition_ReturnsConflict_GAP01()
    {
        var edition = await ApprovedEnEditionAsync();
        await new PublishEditionCommandHandler(_db)
            .Handle(new PublishEditionCommand(_chapter.Id, "en", _producerId), default);

        var result = await new UnscheduleEditionCommandHandler(_db)
            .Handle(new UnscheduleEditionCommand(_chapter.Id, "en", _producerId), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        edition.Status.Should().Be(EditionStatus.Published);
    }

    [Fact]
    public async Task PublishById_TranslatedEditionSchedule_IsSupported_GAP01()
    {
        var edition = await ApprovedEnEditionAsync();

        var result = await new PublishEditionByIdCommandHandler(_db)
            .Handle(new PublishEditionByIdCommand(edition.Id, _producerId, DateTime.UtcNow.AddDays(3), IsSchedule: true), default);

        result.IsSuccess.Should().BeTrue();
        edition.IsScheduledAt(DateTime.UtcNow).Should().BeTrue();
    }

    [Fact]
    public async Task GetEditions_FlagsOriginalLanguage_GAP07()
    {
        var result = await new PanelForge.Application.Features.Chapters.Queries.GetChapterEditions.GetChapterEditionsQueryHandler(_db)
            .Handle(new PanelForge.Application.Features.Chapters.Queries.GetChapterEditions.GetChapterEditionsQuery(_chapter.Id), default);

        result.Value!.Should().Contain(e => e.LanguageCode == "vi" && e.IsOriginal);
        result.Value.Should().Contain(e => e.LanguageCode == "en" && !e.IsOriginal);
    }

    [Fact]
    public async Task Publish_OriginalLanguageBeforeChapterRelease_ReturnsConflict_ChapterStaysApproved()
    {
        await new ApproveChapterCommandHandler(_db, _pages.Object).Handle(new ApproveChapterCommand(_chapter.Id, _producerId), default);
        var vi = ChapterEdition.Create(_chapter.Id, "vi", EditionStatus.Approved);
        vi.SetMonetization(isPaid: false, priceVnd: 0m, freePreviewPages: 0, configuredById: _producerId);
        _db.ChapterEditions.Add(vi);
        _db.SaveChanges();

        var result = await new PublishEditionCommandHandler(_db)
            .Handle(new PublishEditionCommand(_chapter.Id, "vi", _producerId), default);

        // Bản gốc phải đi qua "Phát hành chương" để chương lên Catalog, không được phát hành riêng (BR-24, BR-34)
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("Phát hành chương");
        vi.Status.Should().Be(EditionStatus.Approved);
        _chapter.Status.Should().Be(ChapterStatus.ChapterApproved);
    }

    [Fact]
    public async Task Reopen_WhenReasonProvided_TransitionsToDraft()
    {
        var edition = _db.ChapterEditions.First(e => e.ChapterId == _chapter.Id && e.LanguageCode == "en");
        edition.Approve(Guid.NewGuid(), _producerId);
        _db.SaveChanges();

        var handler = new ReopenEditionCommandHandler(_db);
        var result = await handler.Handle(new ReopenEditionCommand(_chapter.Id, "en", _producerId, "Cần sửa lại dịch trang 1"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(EditionStatus.Draft);
    }

    [Fact]
    public void Domain_Reopen_WhenPublished_ShouldThrow_AndPreserveSnapshot()
    {
        var snapshotId = Guid.NewGuid();
        var edition = ChapterEdition.Create(_chapter.Id, "en");
        edition.Approve(snapshotId, _producerId);
        edition.Publish();

        var act = () => edition.Reopen();

        act.Should().Throw<InvalidOperationException>();
        edition.Status.Should().Be(EditionStatus.Published);
        edition.CurrentSnapshotId.Should().Be(snapshotId);
    }

    [Fact]
    public async Task Reopen_WhenPublished_ReturnsConflict_AndPreservesSnapshot()
    {
        var snapshotId = Guid.NewGuid();
        var edition = _db.ChapterEditions.First(e => e.ChapterId == _chapter.Id && e.LanguageCode == "en");
        edition.Approve(snapshotId, _producerId);
        edition.Publish();
        await _db.SaveChangesAsync();

        var handler = new ReopenEditionCommandHandler(_db);
        var result = await handler.Handle(new ReopenEditionCommand(_chapter.Id, "en", _producerId, "Muốn sửa lại"), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        edition.Status.Should().Be(EditionStatus.Published);
        edition.CurrentSnapshotId.Should().Be(snapshotId);
        _db.ChapterReviews.Should().BeEmpty();
    }

    [Theory]
    [InlineData(EditionStatus.InReview)]
    [InlineData(EditionStatus.EditorApproved)]
    [InlineData(EditionStatus.Approved)]
    public async Task Reopen_PrePublishedStatuses_StillTransitionsToDraft(EditionStatus initialStatus)
    {
        var edition = _db.ChapterEditions.First(e => e.ChapterId == _chapter.Id && e.LanguageCode == "en");
        if (initialStatus >= EditionStatus.InReview) edition.SubmitTranslation(_lettererId);
        if (initialStatus >= EditionStatus.EditorApproved) edition.ReviewApprove();
        if (initialStatus >= EditionStatus.Approved) edition.Approve(Guid.NewGuid(), _producerId);
        await _db.SaveChangesAsync();

        var handler = new ReopenEditionCommandHandler(_db);
        var result = await handler.Handle(new ReopenEditionCommand(_chapter.Id, "en", _producerId, "Hiệu đính"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Status.Should().Be(EditionStatus.Draft);
    }
}

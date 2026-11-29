using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Entities.Content;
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
    public async Task Open_ByNonProducer_IsForbidden()
    {
        var result = await Open(_lettererId, _lettererId);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        _page.TranslationLayers.Should().BeEmpty();
    }

    [Fact]
    public async Task Open_AssigneeWithoutLetterWriterOrArtistRole_IsRejected()
    {
        var result = await Open(_producerId, _editorId);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task Open_WhenChapterNotApproved_IsConflict()
    {
        var draft = Chapter.Create(_series.Id, 2, "Chưa xong").InProduction();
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
    public async Task Upsert_OnlyAssigneeOrProducer_CanWrite()
    {
        await Open(_producerId, _lettererId);
        var copyId = _page.ActiveTranslationLayer("en").Single().ElementId;

        (await Upsert(_otherLettererId, copyId, "Hey")).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);

        var mine = await Upsert(_lettererId, copyId, "Hello", expected: 1);
        mine.IsSuccess.Should().BeTrue(mine.ErrorMessage);
        mine.Value!.Text.Should().Be("Hello");

        (await Upsert(_lettererId, copyId, "Stale", expected: 1)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        var added = await Upsert(_producerId, null, "BOOM");
        added.IsSuccess.Should().BeTrue(added.ErrorMessage);
        added.Value!.SourceElementId.Should().BeNull();
        _page.Elements.Should().HaveCount(1, "bóng thêm ở bản dịch không chạm bản gốc");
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

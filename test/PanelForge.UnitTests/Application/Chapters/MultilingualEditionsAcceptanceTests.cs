using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Commands.ApproveChapter;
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

/// <summary>
/// TASK-56.5 (Q49): một chương tiếng Việt phát hành song song bản en và ja. Mỗi ngôn ngữ đi riêng máy trạng thái D5:
/// trả lại, mở lại hay phát hành một ngôn ngữ không đổi trạng thái ngôn ngữ kia.
/// </summary>
public class MultilingualEditionsAcceptanceTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IPageRepository> _pages = new();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly Guid _publisherId = Guid.NewGuid();
    private readonly Guid _enTranslator = Guid.NewGuid();
    private readonly Guid _jaTranslator = Guid.NewGuid();
    private readonly Chapter _chapter;
    private readonly Page _page;

    public MultilingualEditionsAcceptanceTests()
    {
        var studio = StudioWorkspace.Create("Studio Moon", _producerId);
        _db.StudioWorkspaces.Add(studio);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(studio.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(studio.Id, _editorId, WorkspaceRole.Editor),
            WorkspaceMember.Create(studio.Id, _publisherId, WorkspaceRole.Publisher),
            WorkspaceMember.Create(studio.Id, _enTranslator, WorkspaceRole.Letterer),
            WorkspaceMember.Create(studio.Id, _jaTranslator, WorkspaceRole.Letterer));
        var series = DomainSeries.Create(studio.Id, "Moon Blade", ReadingDirection.RightToLeft);
        series.SetLanguages("vi", ["vi", "en", "ja"]);
        _db.Series.Add(series);
        _db.SeriesMembers.AddRange(
            SeriesMember.Create(series.Id, _enTranslator, WorkspaceRole.Letterer),
            SeriesMember.Create(series.Id, _jaTranslator, WorkspaceRole.Letterer));
        _chapter = Chapter.Create(series.Id, 1, "Khởi đầu").InProduction();
        _db.Chapters.Add(_chapter);
        _page = Page.CreateNew(_chapter.Id, 1, default, 1200, 1800, 300);
        _db.Pages.Add(_page);
        TestGrid.AddApprovedCell(_db, _chapter, _page, _producerId);
        _db.SaveChanges();
    }

    private ChapterEdition Edition(string lang) =>
        _db.ChapterEditions.Single(e => e.ChapterId == _chapter.Id && e.LanguageCode == lang);

    private async Task OpenBothAsync() =>
        (await new OpenEditionsCommandHandler(_db, _pages.Object).Handle(new OpenEditionsCommand(_chapter.Id,
            [new("en", _enTranslator), new("ja", _jaTranslator)], _producerId), default))
        .IsSuccess.Should().BeTrue();

    /// <summary>Chương gốc nghiệm thu, rồi bản dịch qua Editor kiểm tra và Producer nghiệm thu (BR-06: hai người khác nhau).</summary>
    private async Task ApproveTranslationAsync(string lang)
    {
        var edition = Edition(lang);
        _db.PageTranslationReviews.Add(PageTranslationReview.Create(
            edition.Id, _chapter.Id, _page.Id, lang, PageTranslationStatus.Approved));
        edition.Approve(_editorId, _producerId);
        await _db.SaveChangesAsync();
    }

    private Task<Result<ChapterEditionDto>> HandOver(string lang) =>
        new HandOverEditionCommandHandler(_db).Handle(new HandOverEditionCommand(_chapter.Id, lang, _producerId), default);

    private async Task<Result<ChapterEditionDto>> Publish(string lang)
    {
        Edition(lang).SetMonetization(isPaid: false, priceVnd: 0m, freePreviewPages: 0, configuredById: _publisherId);
        await _db.SaveChangesAsync();
        return await new PublishEditionCommandHandler(_db)
            .Handle(new PublishEditionCommand(_chapter.Id, lang, _publisherId), default);
    }

    [Fact]
    public async Task JapanesePublishes_WhileEnglishIsSentBackAndReopened()
    {
        await OpenBothAsync();
        Edition("en").AssigneeUserId.Should().Be(_enTranslator);
        Edition("ja").AssigneeUserId.Should().Be(_jaTranslator);

        (await new ApproveChapterCommandHandler(_db, _pages.Object)
            .Handle(new ApproveChapterCommand(_chapter.Id, _producerId), default)).IsSuccess.Should().BeTrue();
        await ApproveTranslationAsync("en");
        await ApproveTranslationAsync("ja");
        (await HandOver("en")).IsSuccess.Should().BeTrue();
        (await HandOver("ja")).IsSuccess.Should().BeTrue();

        var sentBack = await new SendBackEditionCommandHandler(_db)
            .Handle(new SendBackEditionCommand(_chapter.Id, "en", _publisherId, "Sai tên nhân vật"), default);
        sentBack.IsSuccess.Should().BeTrue(sentBack.ErrorMessage);

        var jaPublished = await Publish("ja");
        jaPublished.IsSuccess.Should().BeTrue(jaPublished.ErrorMessage);
        (await Publish("en")).ErrorCode.Should().Be(ResultErrorCodes.Conflict, "bản en đã bị trả lại, chưa bàn giao lại");

        var reopened = await new ReopenEditionCommandHandler(_db)
            .Handle(new ReopenEditionCommand(_chapter.Id, "en", _producerId, "Sửa tên nhân vật"), default);
        reopened.IsSuccess.Should().BeTrue(reopened.ErrorMessage);

        Edition("en").Status.Should().Be(EditionStatus.Draft);
        Edition("en").AssigneeUserId.Should().Be(_enTranslator);
        var ja = Edition("ja");
        ja.Status.Should().Be(EditionStatus.Published);
        ja.IsHandedOver.Should().BeTrue();
        ja.AssigneeUserId.Should().Be(_jaTranslator);
    }

    [Fact]
    public async Task ReopeningPublishedJapanese_IsRefused_AndEnglishStaysApproved()
    {
        await OpenBothAsync();
        (await new ApproveChapterCommandHandler(_db, _pages.Object)
            .Handle(new ApproveChapterCommand(_chapter.Id, _producerId), default)).IsSuccess.Should().BeTrue();
        await ApproveTranslationAsync("en");
        await ApproveTranslationAsync("ja");
        await HandOver("ja");
        (await Publish("ja")).IsSuccess.Should().BeTrue();

        var reopen = await new ReopenEditionCommandHandler(_db)
            .Handle(new ReopenEditionCommand(_chapter.Id, "ja", _producerId, "Muốn sửa"), default);

        reopen.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        Edition("ja").Status.Should().Be(EditionStatus.Published);
        Edition("en").Status.Should().Be(EditionStatus.Approved);
        Edition("en").IsHandedOver.Should().BeFalse();
    }
}

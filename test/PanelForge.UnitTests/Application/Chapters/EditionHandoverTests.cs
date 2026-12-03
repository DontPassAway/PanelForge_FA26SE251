using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Commands.ApproveChapter;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.Chapters.Commands.HandOffChapter;
using PanelForge.Application.Features.Chapters.Commands.ReopenChapter;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.Publisher.Monetization;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherChapters;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Chapters;

/// <summary>IMP-6.1 / IMP-6.2: bàn giao và trả lại theo từng ấn bản (HP-01..HP-05).</summary>
public class EditionHandoverTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IPageRepository> _pages = new();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _publisherId = Guid.NewGuid();
    private readonly Chapter _chapter;
    private readonly Page _page;
    private readonly ChapterEdition _en;

    public EditionHandoverTests()
    {
        var studio = StudioWorkspace.Create("Studio Moon", _producerId);
        _db.StudioWorkspaces.Add(studio);
#pragma warning disable CS0618 // Publisher cũ ghi ở cấp Workspace vẫn nhận thông báo bàn giao
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(studio.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(studio.Id, _publisherId, WorkspaceRole.Publisher));
#pragma warning restore CS0618

        var series = DomainSeries.Create(studio.Id, "Moon Blade", ReadingDirection.RightToLeft, genre: "Fantasy");
        series.SetLanguages("vi", ["vi", "en"]);
        _db.Series.Add(series);

        _chapter = Chapter.Create(series.Id, 1, "Khởi đầu").InProduction();
        _db.Chapters.Add(_chapter);
        _page = Page.CreateNew(_chapter.Id, 1, default, 1200, 1800, 300);
        _db.Pages.Add(_page);
        _en = ChapterEdition.Create(_chapter.Id, "en");
        _db.ChapterEditions.Add(_en);
        _db.SaveChanges();
    }

    private async Task ApproveChapterAsync() =>
        (await new ApproveChapterCommandHandler(_db, _pages.Object)
            .Handle(new ApproveChapterCommand(_chapter.Id, _producerId), default)).IsSuccess.Should().BeTrue();

    private async Task ApproveEnAsync(bool approvePage = true)
    {
        await ApproveChapterAsync();
        if (approvePage)
            _db.PageTranslationReviews.Add(PageTranslationReview.Create(
                _en.Id, _chapter.Id, _page.Id, "en", PageTranslationStatus.Approved));
        _en.Approve(Guid.NewGuid(), _producerId);
        await _db.SaveChangesAsync();
    }

    private Task<Result<ChapterEditionDto>> HandOver(string lang = "en") =>
        new HandOverEditionCommandHandler(_db).Handle(new HandOverEditionCommand(_chapter.Id, lang, _producerId), default);

    private Task<Result<ChapterEditionDto>> SendBack(string lang = "en", string? reason = "Sai tên nhân vật") =>
        new SendBackEditionCommandHandler(_db).Handle(new SendBackEditionCommand(_chapter.Id, lang, _publisherId, reason), default);

    [Fact]
    public async Task HP01_HandOver_ApprovedTranslation_WithoutOriginalHandoff_NotifiesPublisher()
    {
        await ApproveEnAsync();

        var result = await HandOver();

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.IsHandedOver.Should().BeTrue();
        result.Value.HandedOverAt.Should().NotBeNull();
        _chapter.IsHandedOff.Should().BeFalse("bàn giao bản dịch không bàn giao bản gốc");
        _db.Notifications.Should().Contain(n => n.UserId == _publisherId && n.Type == NotificationType.ChapterHandedOff);

        var queue = await new GetPublisherChaptersQueryHandler(_db).Handle(new GetPublisherChaptersQuery(), default);
        queue.Value!.Items.Should().ContainSingle(c => c.Id == _chapter.Id);
    }

    [Fact]
    public async Task HP02_HandOver_Repeat_IsIdempotent()
    {
        await ApproveEnAsync();
        var first = await HandOver();
        var reviewsAfterFirst = _db.ChapterReviews.Count();

        var second = await HandOver();

        second.IsSuccess.Should().BeTrue();
        second.Value!.HandedOverAt.Should().Be(first.Value!.HandedOverAt);
        second.Value.Version.Should().Be(first.Value.Version);
        _db.ChapterReviews.Count().Should().Be(reviewsAfterFirst);
    }

    [Fact]
    public async Task HP03_HandOver_WhenEditionNotApproved_Conflict()
    {
        await ApproveChapterAsync();

        var result = await HandOver();

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        _en.IsHandedOver.Should().BeFalse();
    }

    [Fact]
    public async Task HP03_HandOver_WhenPageNotApproved_Conflict()
    {
        await ApproveEnAsync(approvePage: false);

        var result = await HandOver();

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task HP03_HandOver_AfterReopenChapter_NeedsReapproval()
    {
        await ApproveEnAsync();
        (await HandOver()).IsSuccess.Should().BeTrue();

        await new ReopenChapterCommandHandler(_db).Handle(new ReopenChapterCommand(_chapter.Id, _producerId, "Sửa thoại"), default);

        _en.IsHandedOver.Should().BeFalse();
        _en.Status.Should().Be(EditionStatus.Draft);
        var result = await HandOver();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task HandOver_Original_HandsOffChapter_AndLegacyHandOffMarksOriginalEdition()
    {
        await ApproveChapterAsync();

        var result = await HandOver("vi");

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.IsHandedOver.Should().BeTrue();
        _chapter.IsHandedOff.Should().BeTrue();
        _en.IsHandedOver.Should().BeFalse("bàn giao bản gốc không kéo theo bản dịch");

        var legacy = await new HandOffChapterCommandHandler(_db).Handle(new HandOffChapterCommand(_chapter.Id, _producerId), default);
        legacy.ErrorCode.Should().Be(ResultErrorCodes.Conflict, "chương đã bàn giao qua ấn bản gốc");
    }

    [Fact]
    public async Task LegacyChapterHandOff_MarksOriginalEditionHandedOver()
    {
        await ApproveChapterAsync();

        var result = await new HandOffChapterCommandHandler(_db).Handle(new HandOffChapterCommand(_chapter.Id, _producerId), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        _db.ChapterEditions.Single(e => e.ChapterId == _chapter.Id && e.LanguageCode == "vi").IsHandedOver.Should().BeTrue();
    }

    [Fact]
    public async Task HP05_SendBack_RequiresReason()
    {
        await ApproveEnAsync();
        await HandOver();

        var result = await SendBack(reason: "  ");

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        _en.IsHandedOver.Should().BeTrue();
    }

    [Fact]
    public async Task HP05_SendBack_OnlyChosenEdition_NotifiesProducer_AndBlocksPublish()
    {
        await ApproveEnAsync();
        await HandOver("vi");
        await HandOver();

        var result = await SendBack();

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.IsHandedOver.Should().BeFalse();
        result.Value.SendBackReason.Should().Be("Sai tên nhân vật");
        result.Value.Status.Should().Be(EditionStatus.Approved);
        _chapter.IsHandedOff.Should().BeTrue("trả lại bản dịch không đụng tới bản gốc");
        _db.ChapterEditions.Single(e => e.ChapterId == _chapter.Id && e.LanguageCode == "vi").IsHandedOver.Should().BeTrue();
        _db.ChapterReviews.Should().Contain(r => r.Action == ChapterReviewAction.PublisherSentBack);
        _db.Notifications.Should().Contain(n => n.UserId == _producerId && n.Type == NotificationType.EditionSentBack);

        _en.SetMonetization(isPaid: false, priceVnd: 0m, freePreviewPages: 0, configuredById: _publisherId);
        await _db.SaveChangesAsync();
        var publish = await new PublishEditionCommandHandler(_db).Handle(new PublishEditionCommand(_chapter.Id, "en", _publisherId), default);
        publish.ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        var manage = await new GetChapterManageQueryHandler(_db).Handle(new GetChapterManageQuery(_chapter.Id), default);
        var en = manage.Value!.Languages.Single(l => l.Language == "en");
        en.IsHandedOver.Should().BeFalse();
        en.SendBackReason.Should().Be("Sai tên nhân vật");
        en.PublishBlockers.Should().Contain("RequiresHandoff");

        (await HandOver()).Value!.SendBackReason.Should().BeNull("bàn giao lại xoá lần trả lại");
    }

    [Fact]
    public async Task HP05_SendBack_Original_RevokesChapterHandOff()
    {
        await ApproveChapterAsync();
        await HandOver("vi");

        var result = await SendBack("vi");

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        _chapter.IsHandedOff.Should().BeFalse();
    }

    [Fact]
    public async Task HP05_SendBack_WhenNotHandedOver_Conflict()
    {
        await ApproveEnAsync();

        var result = await SendBack();

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }
}

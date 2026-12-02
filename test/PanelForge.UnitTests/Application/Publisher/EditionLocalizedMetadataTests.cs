using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Catalog;
using PanelForge.Application.Features.Publisher.Localization;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Publisher;

/// <summary>GAP-03 (REL-12, BR-34): tên / giới thiệu bộ truyện và tên chương theo ấn bản ngôn ngữ, fallback bản gốc.</summary>
public class EditionLocalizedMetadataTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _publisherId = Guid.NewGuid();
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;

    public EditionLocalizedMetadataTests()
    {
        var studio = StudioWorkspace.Create("Studio Moon", Guid.NewGuid());
        _db.StudioWorkspaces.Add(studio);
        _series = DomainSeries.Create(studio.Id, "Lưỡi Kiếm Trăng", ReadingDirection.RightToLeft, "Truyện gốc", "Fantasy");
        _series.SetLanguages("vi", ["vi", "en"]);
        _db.Series.Add(_series);

        _chapter = Chapter.Create(_series.Id, 1, "Khởi đầu");
        typeof(Chapter).GetProperty(nameof(Chapter.Status))!.SetValue(_chapter, ChapterStatus.HandedOffAndPublished);
        typeof(Chapter).GetProperty(nameof(Chapter.PublishedAt))!.SetValue(_chapter, DateTime.UtcNow.AddDays(-1));
        _db.Chapters.Add(_chapter);

        var vi = ChapterEdition.Create(_chapter.Id, "vi", EditionStatus.Approved);
        vi.Publish(DateTime.UtcNow.AddDays(-1));
        var en = ChapterEdition.Create(_chapter.Id, "en", EditionStatus.Approved);
        en.Publish(DateTime.UtcNow.AddDays(-1));
        _db.ChapterEditions.AddRange(vi, en);
        _db.SaveChanges();
    }

    private Task<Result<SeriesEditionMetadataDto>> Set(string lang, string title, string? synopsis,
        params EditionChapterTitleInput[] chapters) =>
        new SetSeriesEditionMetadataCommandHandler(_db).Handle(
            new SetSeriesEditionMetadataCommand(_series.Id, lang, title, synopsis, chapters, _publisherId), default);

    [Fact]
    public async Task Get_WithoutLocalization_FallsBackToOriginal()
    {
        var dto = (await new GetSeriesEditionMetadataQueryHandler(_db)
            .Handle(new GetSeriesEditionMetadataQuery(_series.Id, "en"), default)).Value!;

        dto.IsLocalized.Should().BeFalse();
        dto.Title.Should().Be("Lưỡi Kiếm Trăng");
        dto.Chapters.Single().LocalizedTitle.Should().BeNull();
    }

    [Fact]
    public async Task Set_StoresSeriesAndChapterTitles_AndAudits()
    {
        var result = await Set("en", "Moon Blade", "The original", new EditionChapterTitleInput(_chapter.Id, "Beginning"));

        result.IsSuccess.Should().BeTrue();
        result.Value!.IsLocalized.Should().BeTrue();
        result.Value.Title.Should().Be("Moon Blade");
        result.Value.OriginalTitle.Should().Be("Lưỡi Kiếm Trăng");
        result.Value.Chapters.Single().LocalizedTitle.Should().Be("Beginning");
        _db.AuditLogs.Should().ContainSingle(a => a.Action == SetSeriesEditionMetadataCommandHandler.AuditAction);

        // Sửa lần hai cập nhật cùng dòng, không tạo bản trùng
        (await Set("en", "Moon Blade II", null)).IsSuccess.Should().BeTrue();
        _db.SeriesLocalizations.Should().ContainSingle().Which.Title.Should().Be("Moon Blade II");
    }

    [Fact]
    public async Task Set_OriginalLanguage_ReturnsValidation()
    {
        (await Set("vi", "Tên khác", null)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task Set_ChapterOfAnotherSeries_ReturnsValidation()
    {
        (await Set("en", "Moon Blade", null, new EditionChapterTitleInput(Guid.NewGuid(), "X")))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        _db.SeriesLocalizations.Should().BeEmpty();
    }

    [Fact]
    public async Task Catalog_ReturnsLocalizedTextForSelectedLanguage_WithFallback()
    {
        await Set("en", "Moon Blade", "The original", new EditionChapterTitleInput(_chapter.Id, "Beginning"));

        var en = (await new GetPublicSeriesDetailQueryHandler(_db, Mock.Of<ICurrentUserService>())
            .Handle(new GetPublicSeriesDetailQuery(_series.Id, "en"), default)).Value!;
        en.Title.Should().Be("Moon Blade");
        en.Synopsis.Should().Be("The original");
        en.Chapters.Single().Title.Should().Be("Beginning");

        var vi = (await new GetPublicSeriesDetailQueryHandler(_db, Mock.Of<ICurrentUserService>())
            .Handle(new GetPublicSeriesDetailQuery(_series.Id, "vi"), default)).Value!;
        vi.Title.Should().Be("Lưỡi Kiếm Trăng");
        vi.Chapters.Single().Title.Should().Be("Khởi đầu");

        var list = (await new GetPublicCatalogQueryHandler(_db).Handle(new GetPublicCatalogQuery(Language: "en"), default)).Value!;
        list.Items.Single().Title.Should().Be("Moon Blade");
        (await new GetPublicCatalogQueryHandler(_db).Handle(new GetPublicCatalogQuery(), default)).Value!
            .Items.Single().Title.Should().Be("Lưỡi Kiếm Trăng");
    }

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    [Fact]
    public async Task EditionCover_RequiresMetadataFirst_ThenCatalogUsesLocalizedCover()
    {
        var storage = new Mock<PanelForge.Application.Common.Interfaces.Services.IAssetStorage>();
        var handler = new SetSeriesEditionCoverCommandHandler(_db, storage.Object);

        (await handler.Handle(new SetSeriesEditionCoverCommand(_series.Id, "en", _publisherId, Png), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);

        await Set("en", "Moon Blade", null);
        var result = await handler.Handle(new SetSeriesEditionCoverCommand(_series.Id, "en", _publisherId, Png), default);
        result.IsSuccess.Should().BeTrue();
        result.Value!.CoverUrl.Should().StartWith($"/api/catalog/series/{_series.Id}/cover?lang=en&v=");

        var en = (await new GetPublicSeriesDetailQueryHandler(_db, Mock.Of<ICurrentUserService>())
            .Handle(new GetPublicSeriesDetailQuery(_series.Id, "en"), default)).Value!;
        en.CoverUrl.Should().Be(result.Value.CoverUrl);
        (await new GetPublicCatalogQueryHandler(_db).Handle(new GetPublicCatalogQuery(), default)).Value!
            .Items.Single().CoverUrl.Should().BeNull("bản gốc chưa có bìa");

        (await handler.Handle(new SetSeriesEditionCoverCommand(_series.Id, "en", _publisherId, null), default))
            .Value!.CoverUrl.Should().BeNull();
    }
}

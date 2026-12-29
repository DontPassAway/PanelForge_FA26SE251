using PanelForge.Application.Common.Interfaces.Services;
using Moq;
using FluentAssertions;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Catalog;
using PanelForge.Application.Features.MasterData.PipelineTemplates.Queries.GetPipelineTemplates;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.MasterData;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Catalog;

/// <summary>BR-23 / BR-24: public catalog chỉ lộ Series có chương Published và chỉ các chương đó.</summary>
public class PublicCatalogQueryTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly DomainSeries _published;
    private readonly DomainSeries _inProduction;
    private readonly Chapter _publishedChapter;

    public PublicCatalogQueryTests()
    {
        var studio = StudioWorkspace.Create("Studio Moon", Guid.NewGuid());
        _db.StudioWorkspaces.Add(studio);

        _published = DomainSeries.Create(studio.Id, "Moon Blade", ReadingDirection.RightToLeft, "Synopsis", "Fantasy");
        _inProduction = DomainSeries.Create(studio.Id, "Secret Project", ReadingDirection.LeftToRight, genre: "Fantasy");
        _db.Series.AddRange(_published, _inProduction);

        _publishedChapter = Chapter.Create(_published.Id, 1, "Khởi đầu");
        SetPublished(_publishedChapter, new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc));
        _db.Chapters.AddRange(
            _publishedChapter,
            Chapter.Create(_published.Id, 2, "Chưa phát hành"),
            Chapter.Create(_inProduction.Id, 1, "Bản nháp"));

        _db.SaveChanges();
    }

    // Luồng Approve → Lock → Publish thuộc CF5; test đặt trạng thái trực tiếp
    private static void SetPublished(Chapter chapter, DateTime publishedAt)
    {
        typeof(Chapter).GetProperty(nameof(Chapter.Status))!.SetValue(chapter, ChapterStatus.HandedOffAndPublished);
        typeof(Chapter).GetProperty(nameof(Chapter.PublishedAt))!.SetValue(chapter, publishedAt);
    }

    [Fact]
    public async Task List_ShouldOnlyContainSeriesWithPublishedChapters()
    {
        var result = await new GetPublicCatalogQueryHandler(_db).Handle(new GetPublicCatalogQuery(), default);

        var item = result.Value!.Items.Should().ContainSingle().Subject;
        item.Id.Should().Be(_published.Id);
        item.StudioName.Should().Be("Studio Moon");
        item.PublishedChapterCount.Should().Be(1);
        item.LatestPublishedAt.Should().Be(new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc));
        result.Value.TotalCount.Should().Be(1);
    }

    [Fact]
    public async Task List_ExcludesDeletedStudiosFromCountAndResults()
    {
        _db.StudioWorkspaces.Single().IsDeleted = true;
        await _db.SaveChangesAsync();

        var result = await new GetPublicCatalogQueryHandler(_db).Handle(new GetPublicCatalogQuery(), default);
        result.Value!.Items.Should().BeEmpty();
        result.Value.TotalCount.Should().Be(0);
    }

    [Fact]
    public async Task List_ShouldFindPublishedSynopsis()
    {
        var result = await new GetPublicCatalogQueryHandler(_db).Handle(new GetPublicCatalogQuery(Search: "synopsis"), default);
        result.Value!.Items.Should().ContainSingle().Which.Id.Should().Be(_published.Id);
    }

    [Fact]
    public async Task List_ShouldFindByStudioName()
    {
        var studioName = _db.StudioWorkspaces.Single().Name;

        var result = await new GetPublicCatalogQueryHandler(_db).Handle(new GetPublicCatalogQuery(Search: studioName.ToUpperInvariant()), default);
        result.Value!.Items.Should().ContainSingle().Which.Id.Should().Be(_published.Id);
    }

    [Fact]
    public async Task List_ShouldFilterBySearchAndGenre()
    {
        var handler = new GetPublicCatalogQueryHandler(_db);

        (await handler.Handle(new GetPublicCatalogQuery(Search: "moon"), default)).Value!.TotalCount.Should().Be(1);
        (await handler.Handle(new GetPublicCatalogQuery(Search: "secret"), default)).Value!.TotalCount.Should().Be(0);
        (await handler.Handle(new GetPublicCatalogQuery(Genre: "Romance"), default)).Value!.TotalCount.Should().Be(0);
    }

    private DomainSeries AddPublishedSeries(string title, DateTime publishedAt, DateTime createdAt, bool completed, int views)
    {
        var series = DomainSeries.Create(_published.WorkspaceId, title, ReadingDirection.LeftToRight, genre: "Fantasy");
        series.CreatedAt = createdAt;
        series.SetCompleted(completed);
        var chapter = Chapter.Create(series.Id, 1, "Một");
        SetPublished(chapter, publishedAt);
        _db.Series.Add(series);
        _db.Chapters.Add(chapter);
        for (var i = 0; i < views; i++)
            _db.ChapterViews.Add(ChapterView.Create(chapter.Id, series.Id, $"u:{title}:{i}", DateTime.UtcNow.AddHours(-1)));
        _db.SaveChanges();
        return series;
    }

    [Fact]
    public async Task List_FiltersByStatus()
    {
        var done = AddPublishedSeries("Done Story", new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc), DateTime.UtcNow, completed: true, views: 0);
        var handler = new GetPublicCatalogQueryHandler(_db);

        (await handler.Handle(new GetPublicCatalogQuery(Status: "completed"), default)).Value!.Items
            .Should().ContainSingle().Which.Id.Should().Be(done.Id);
        (await handler.Handle(new GetPublicCatalogQuery(Status: "ONGOING"), default)).Value!.Items
            .Should().ContainSingle().Which.Id.Should().Be(_published.Id);
        (await handler.Handle(new GetPublicCatalogQuery(Status: "all"), default)).Value!.TotalCount.Should().Be(2);
    }

    [Fact]
    public async Task List_SortsByUpdatedViewsOrNewest()
    {
        // _published: chương 2026-09-01, 0 lượt đọc, tạo lúc dựng test (mới nhất).
        var popular = AddPublishedSeries("Popular", new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), false, views: 3);
        var recent = AddPublishedSeries("Recent", new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), false, views: 1);
        var handler = new GetPublicCatalogQueryHandler(_db);

        async Task<IEnumerable<Guid>> Ids(string? sort) =>
            (await handler.Handle(new GetPublicCatalogQuery(Sort: sort), default)).Value!.Items.Select(i => i.Id);

        (await Ids(null)).Should().Equal(recent.Id, _published.Id, popular.Id);
        (await Ids("views")).Should().Equal(popular.Id, recent.Id, _published.Id);
        (await Ids("newest")).Should().Equal(_published.Id, popular.Id, recent.Id);
    }

    [Fact]
    public async Task List_RejectsUnknownStatusOrSort()
    {
        var handler = new GetPublicCatalogQueryHandler(_db);

        (await handler.Handle(new GetPublicCatalogQuery(Status: "paused"), default)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await handler.Handle(new GetPublicCatalogQuery(Sort: "likes"), default)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    private void AddEdition(string language, DateTime? publishAt)
    {
        var edition = ChapterEdition.Create(_publishedChapter.Id, language, EditionStatus.Approved);
        edition.Publish(publishAt);
        _db.ChapterEditions.Add(edition);
        _db.SaveChanges();
    }

    [Fact]
    public async Task List_ExposesAvailableAndOriginalLanguages_GAP05()
    {
        AddEdition("en", null);

        var item = (await new GetPublicCatalogQueryHandler(_db).Handle(new GetPublicCatalogQuery(), default)).Value!.Items.Single();

        item.OriginalLanguage.Should().Be(_published.OriginalLanguage);
        item.AvailableLanguages.Should().Equal(_published.OriginalLanguage, "en");
    }

    [Fact]
    public async Task List_FiltersByLanguage_AndHidesScheduledEditions_GAP05()
    {
        var handler = new GetPublicCatalogQueryHandler(_db);
        AddEdition("en", DateTime.UtcNow.AddDays(1)); // hẹn giờ, chưa lên Catalog

        (await handler.Handle(new GetPublicCatalogQuery(Language: "en"), default)).Value!.TotalCount.Should().Be(0);
        (await handler.Handle(new GetPublicCatalogQuery(Language: _published.OriginalLanguage), default)).Value!.TotalCount.Should().Be(1);
        (await handler.Handle(new GetPublicCatalogQuery(), default)).Value!.Items.Single()
            .AvailableLanguages.Should().Equal(_published.OriginalLanguage);
        (await handler.Handle(new GetPublicCatalogQuery(Language: "xx"), default)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task List_FilterByTranslatedLanguage_IncludesLiveEdition_GAP05()
    {
        AddEdition("en", null);

        var result = await new GetPublicCatalogQueryHandler(_db).Handle(new GetPublicCatalogQuery(Language: "EN"), default);

        result.Value!.Items.Should().ContainSingle().Which.Id.Should().Be(_published.Id);
    }

    [Fact]
    public async Task Detail_ShouldListOnlyPublishedChapters()
    {
        var result = await new GetPublicSeriesDetailQueryHandler(_db, Mock.Of<ICurrentUserService>()).Handle(new GetPublicSeriesDetailQuery(_published.Id), default);

        result.Value!.Chapters.Should().ContainSingle().Which.Id.Should().Be(_publishedChapter.Id);
    }

    [Fact]
    public async Task Detail_OfSeriesWithoutPublishedChapters_ShouldBeNotFound()
    {
        var result = await new GetPublicSeriesDetailQueryHandler(_db, Mock.Of<ICurrentUserService>()).Handle(new GetPublicSeriesDetailQuery(_inProduction.Id), default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    [Fact]
    public async Task PipelineTemplates_ActiveOnly_ShouldHideInactiveTemplates()
    {
        var active = PipelineTemplate.Create("MANGA", "Manga Standard", isDefault: true);
        var inactive = PipelineTemplate.Create("OLD", "Old template");
        inactive.Update(inactive.Name, inactive.Description, false, isActive: false);
        _db.PipelineTemplates.AddRange(active, inactive);
        await _db.SaveChangesAsync();

        var handler = new GetPipelineTemplatesQueryHandler(_db);

        (await handler.Handle(new GetPipelineTemplatesQuery(ActiveOnly: true), default)).Value!
            .Select(t => t.Code).Should().Equal("MANGA");
        (await handler.Handle(new GetPipelineTemplatesQuery(), default)).Value!.Should().HaveCount(2);
    }

    [Fact]
    public async Task ListAndDetail_ExposeCoverStatusAndCreatedAt()
    {
        var sha = new string('a', 64);
        _published.SetCover(sha);
        _published.SetCompleted(true);
        await _db.SaveChangesAsync();

        var item = (await new GetPublicCatalogQueryHandler(_db).Handle(new GetPublicCatalogQuery(), default)).Value!.Items.Single();
        item.CoverUrl.Should().Be($"/api/catalog/series/{_published.Id}/cover?v=aaaaaaaaaaaa");
        item.IsCompleted.Should().BeTrue();
        item.CreatedAt.Should().Be(_published.CreatedAt);

        var detail = (await new GetPublicSeriesDetailQueryHandler(_db, Mock.Of<ICurrentUserService>())
            .Handle(new GetPublicSeriesDetailQuery(_published.Id), default)).Value!;
        detail.CoverUrl.Should().Be(item.CoverUrl);
        detail.IsCompleted.Should().BeTrue();
    }

    [Fact]
    public async Task SeriesCover_IsNotServedForSeriesWithoutPublishedChapter()
    {
        _inProduction.SetCover(new string('b', 64));
        await _db.SaveChangesAsync();
        var storage = new Mock<IAssetStorage>(MockBehavior.Strict);

        var result = await new GetPublicSeriesCoverQueryHandler(_db, storage.Object)
            .Handle(new GetPublicSeriesCoverQuery(_inProduction.Id), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    [Fact]
    public async Task ListAndDetail_ExposeRatingAndReleaseSchedule_TASK41()
    {
        var rated = AddPublishedSeries("Star Road", DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(-10), false, 0);
        typeof(DomainSeries).GetProperty(nameof(DomainSeries.ReleaseScheduleJson))!.SetValue(rated, "Hàng tuần Thứ 6, 20h");
        _db.SeriesRatings.AddRange(
            SeriesRating.Create(rated.Id, Guid.NewGuid(), 5, "vi"),
            SeriesRating.Create(rated.Id, Guid.NewGuid(), 4, "vi"),
            SeriesRating.Create(rated.Id, Guid.NewGuid(), 4, "en"));
        _db.SaveChanges();

        var list = await new GetPublicCatalogQueryHandler(_db).Handle(new GetPublicCatalogQuery(), default);
        var item = list.Value!.Items.Single(i => i.Id == rated.Id);
        item.RatingAverage.Should().Be(4.33);
        item.RatingCount.Should().Be(3);
        item.ReleaseSchedule!.Days.Should().Equal(5);
        item.ReleaseSchedule.Time.Should().Be("20:00");
        item.ReleaseSchedule.TimeZone.Should().Be("Asia/Ho_Chi_Minh");
        item.ReleaseSchedule.Text.Should().Be("Hàng tuần Thứ 6, 20h");

        // Chưa có đánh giá và chưa đặt lịch: 0 sao, lịch null.
        var plain = list.Value.Items.Single(i => i.Id == _published.Id);
        plain.RatingAverage.Should().Be(0);
        plain.RatingCount.Should().Be(0);
        plain.ReleaseSchedule.Should().BeNull();

        var detail = await new GetPublicSeriesDetailQueryHandler(_db, Mock.Of<ICurrentUserService>())
            .Handle(new GetPublicSeriesDetailQuery(rated.Id), default);
        detail.Value!.RatingAverage.Should().Be(item.RatingAverage);
        detail.Value.RatingCount.Should().Be(item.RatingCount);
        detail.Value.ReleaseSchedule.Should().BeEquivalentTo(item.ReleaseSchedule);
    }
}

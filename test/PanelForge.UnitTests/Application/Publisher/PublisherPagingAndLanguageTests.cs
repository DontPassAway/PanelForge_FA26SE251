using FluentAssertions;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherChapters;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherRevenue;
using PanelForge.Application.Features.Publisher.Queries.GetPublisherSeries;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Publisher;

/// <summary>TASK-84: lọc ngôn ngữ cho danh sách chương Publisher, phân trang Series và Doanh thu.</summary>
public class PublisherPagingAndLanguageTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly List<DomainSeries> _series = [];

    public PublisherPagingAndLanguageTests()
    {
        var studio = StudioWorkspace.Create("Studio Moon", _producerId);
        _db.StudioWorkspaces.Add(studio);
        foreach (var title in new[] { "Alpha", "Beta", "Gamma" })
        {
            var s = DomainSeries.Create(studio.Id, title, ReadingDirection.RightToLeft, genre: "Fantasy");
            _series.Add(s);
            _db.Series.Add(s);
        }
        _db.SaveChanges();
    }

    [Fact]
    public async Task Chapters_FilteredByLanguage_OnlyReturnsHandedOverEditions()
    {
        var original = Chapter.Create(_series[0].Id, 1, "Original").InProduction();
        original.Approve();
        original.HandOff(_producerId);

        var englishOnly = Chapter.Create(_series[0].Id, 2, "English").InProduction();
        englishOnly.Approve();
        var en = ChapterEdition.Create(englishOnly.Id, "en");
        en.Approve(Guid.NewGuid(), _producerId);
        en.HandOver(_producerId);

        _db.Chapters.AddRange(original, englishOnly);
        _db.ChapterEditions.Add(en);
        await _db.SaveChangesAsync();

        var handler = new GetPublisherChaptersQueryHandler(_db);
        async Task<IEnumerable<Guid>> Ids(string? language) =>
            (await handler.Handle(new GetPublisherChaptersQuery(Language: language), default)).Value!.Items.Select(c => c.Id);

        (await Ids(null)).Should().BeEquivalentTo([original.Id, englishOnly.Id]);
        (await Ids("vi")).Should().Equal(original.Id);
        (await Ids("EN")).Should().Equal(englishOnly.Id);
        (await Ids("ja")).Should().BeEmpty();

        var invalid = await handler.Handle(new GetPublisherChaptersQuery(Language: "xx"), default);
        invalid.IsSuccess.Should().BeFalse();
        invalid.ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task Series_WithoutPaging_ReturnsAll_WithPaging_ReturnsSliceAndTotal()
    {
        var handler = new GetPublisherSeriesQueryHandler(_db);

        var all = (await handler.Handle(new GetPublisherSeriesQuery(SortBy: "az"), default)).Value!;
        all.Items.Select(s => s.Title).Should().Equal("Alpha", "Beta", "Gamma");
        all.TotalCount.Should().Be(3);

        var page2 = (await handler.Handle(new GetPublisherSeriesQuery(SortBy: "az", Page: 2, PageSize: 2), default)).Value!;
        page2.Items.Select(s => s.Title).Should().Equal("Gamma");
        page2.TotalCount.Should().Be(3);
        page2.PageIndex.Should().Be(2);
        page2.TotalPages.Should().Be(2);
    }

    [Fact]
    public async Task Revenue_WithPaging_SlicesSeriesButKeepsTotals()
    {
        var handler = new GetPublisherRevenueQueryHandler(_db);

        var all = (await handler.Handle(new GetPublisherRevenueQuery(), default)).Value!;
        all.Series.Should().HaveCount(3);
        all.TotalCount.Should().Be(3);
        all.Page.Should().BeNull();

        var page1 = (await handler.Handle(new GetPublisherRevenueQuery(Page: 1, PageSize: 2), default)).Value!;
        page1.Series.Select(s => s.SeriesTitle).Should().Equal("Alpha", "Beta");
        page1.TotalCount.Should().Be(3);
        page1.Page.Should().Be(1);
        page1.PageSize.Should().Be(2);
        page1.Summary.Should().Be(all.Summary);
    }
}

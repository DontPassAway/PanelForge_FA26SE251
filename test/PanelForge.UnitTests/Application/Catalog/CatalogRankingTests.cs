using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Catalog;
using PanelForge.Application.Features.Catalog.Rankings;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Catalog;

/// <summary>
/// TASK-35: bảng xếp hạng công khai từ lượt đọc thật (chapter_views). Dữ liệu chỉ tạo trong DB InMemory riêng của từng test.
/// </summary>
public class CatalogRankingTests
{
    private readonly string _dbName = Guid.NewGuid().ToString();
    private readonly PanelForgeDbContext _db;
    private readonly StudioWorkspace _studio;
    private readonly DateTime _now = DateTime.UtcNow;

    public CatalogRankingTests()
    {
        _db = InMemoryDb.Create(databaseName: _dbName);
        _studio = StudioWorkspace.Create("Studio Moon", Guid.NewGuid());
        _db.StudioWorkspaces.Add(_studio);
        _db.SaveChanges();
    }

    // ─── helpers ────────────────────────────────────────────────────────────

    private DomainSeries AddSeries(string title, string genre = "Fantasy", string? cover = null)
    {
        var s = DomainSeries.Create(_studio.Id, title, ReadingDirection.RightToLeft, "Synopsis", genre);
        if (cover is not null) s.SetCover(cover);
        _db.Series.Add(s);
        _db.SaveChanges();
        return s;
    }

    private Chapter AddChapter(DomainSeries s, decimal number, bool published = true, DateTime? publishedAt = null)
    {
        var c = PanelForge.Domain.Entities.Content.Chapter.Create(s.Id, number, $"Chương {number}");
        if (published)
        {
            typeof(Chapter).GetProperty(nameof(Chapter.Status))!.SetValue(c, ChapterStatus.HandedOffAndPublished);
            typeof(Chapter).GetProperty(nameof(Chapter.PublishedAt))!.SetValue(c, publishedAt ?? _now.AddDays(-60));
        }
        _db.Chapters.Add(c);
        _db.SaveChanges();
        return c;
    }

    private void AddViews(Chapter c, int count, DateTime at)
    {
        for (var i = 0; i < count; i++)
            _db.ChapterViews.Add(ChapterView.Create(c.Id, c.SeriesId, $"u:{Guid.NewGuid():N}", at));
        _db.SaveChanges();
    }

    /// <summary>Lượt đọc trên chương nháp (không bao giờ được xếp hạng) chỉ để đánh dấu mốc bắt đầu có lịch sử.</summary>
    private void HistoryMarker(DateTime at)
    {
        var s = AddSeries("~history-marker");
        AddViews(AddChapter(s, 1, published: false), 1, at);
    }

    private Task<Result<RankingPageDto>> Rankings(
        string? type = null, string? period = null, string? metric = null, string? genre = null, int page = 1, int pageSize = 20) =>
        new GetCatalogRankingsQueryHandler(_db).Handle(new GetCatalogRankingsQuery(type, period, metric, genre, page, pageSize), default);

    private RankingWindow Week => RankingWindow.For(RankingPeriods.Week, _now);

    // ─── series / chapter aggregation ───────────────────────────────────────

    [Fact]
    public async Task SeriesRanking_SumsChapterReads_EachSeriesAppearsOnce()
    {
        var a = AddSeries("Alpha");
        var b = AddSeries("Beta");
        var a1 = AddChapter(a, 1); var a2 = AddChapter(a, 2); var b1 = AddChapter(b, 1);
        AddViews(a1, 3, Week.Start!.Value); AddViews(a2, 2, Week.Start!.Value); AddViews(b1, 4, Week.Start!.Value);

        var page = (await Rankings()).Value!;

        page.Items.Select(i => i.SeriesId).Should().OnlyHaveUniqueItems();
        page.Items.Select(i => (i.SeriesTitle, i.Rank, i.ReadCount)).Should().Equal(("Alpha", 1, 5L), ("Beta", 2, 4L));
        page.Items[0].MetricValue.Should().Be(5);
        page.Items[0].EntryType.Should().Be("series");
        page.Items[0].LatestChapter!.ChapterId.Should().Be(a2.Id);
        page.Items[0].ChapterId.Should().BeNull();
        page.TotalCount.Should().Be(2);
    }

    [Fact]
    public async Task ChapterRanking_EachChapterOnce_SeveralFromSameSeriesAllowed()
    {
        var a = AddSeries("Alpha");
        var b = AddSeries("Beta");
        var a1 = AddChapter(a, 1); var a2 = AddChapter(a, 2); var b1 = AddChapter(b, 1);
        AddViews(a1, 3, Week.Start!.Value); AddViews(a2, 2, Week.Start!.Value); AddViews(b1, 4, Week.Start!.Value);

        var page = (await Rankings(type: "chapter")).Value!;

        page.Items.Select(i => i.ChapterId).Should().Equal(b1.Id, a1.Id, a2.Id);
        page.Items.Select(i => i.Rank).Should().Equal(1, 2, 3);
        page.Items[1].SeriesId.Should().Be(a.Id);
        page.Items[1].ChapterNumber.Should().Be(1);
        page.Items[1].ChapterPublishedAt.Should().NotBeNull();
        page.Items[1].LatestChapter.Should().BeNull();
    }

    // ─── periods ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("day")]
    [InlineData("week")]
    [InlineData("month")]
    [InlineData("all")]
    public async Task Period_CountsOnlyReadsInsideHalfOpenWindow(string period)
    {
        var s = AddSeries("Alpha");
        var c = AddChapter(s, 1);
        var w = RankingWindow.For(period, _now);
        var inside = w.Start ?? _now.AddYears(-1);
        AddViews(c, 2, inside);                                   // start <= ts
        AddViews(c, 1, (w.Start ?? _now).AddTicks(-1));           // ngay trước kỳ

        var item = (await Rankings(period: period)).Value!.Items.Single();

        item.ReadCount.Should().Be(period == "all" ? 3 : 2);
    }

    [Fact]
    public void Window_UsesBusinessTimezoneCalendarBoundaries()
    {
        var utc = new DateTime(2026, 12, 9, 18, 30, 0, DateTimeKind.Utc); // 01:30 thứ Năm 10/12 giờ VN

        var day = RankingWindow.For("day", utc);
        day.Start.Should().Be(new DateTime(2026, 12, 9, 17, 0, 0));
        day.End.Should().Be(new DateTime(2026, 12, 10, 17, 0, 0));
        day.PreviousStart.Should().Be(new DateTime(2026, 12, 8, 17, 0, 0));
        day.PreviousEnd.Should().Be(day.Start);

        RankingWindow.For("week", utc).Start.Should().Be(new DateTime(2026, 12, 6, 17, 0, 0)); // thứ Hai 07/12
        var month = RankingWindow.For("month", utc);
        month.Start.Should().Be(new DateTime(2026, 11, 30, 17, 0, 0));
        month.PreviousStart.Should().Be(new DateTime(2026, 10, 31, 17, 0, 0));

        RankingWindow.For("all", utc).Should().Be(new RankingWindow(null, null, null, null));
    }

    // ─── eligibility ────────────────────────────────────────────────────────

    [Fact]
    public async Task ExcludesDraftScheduledDeletedChaptersAndDeletedSeries()
    {
        var s = AddSeries("Alpha");
        var ok = AddChapter(s, 1);
        var draft = AddChapter(s, 2, published: false);
        var scheduled = AddChapter(s, 3, publishedAt: _now.AddDays(3));
        var deleted = AddChapter(s, 4);
        var gone = AddSeries("Gone");
        var goneChapter = AddChapter(gone, 1);
        foreach (var c in new[] { ok, draft, scheduled, deleted, goneChapter }) AddViews(c, 2, Week.Start!.Value);
        deleted.IsDeleted = true;
        gone.IsDeleted = true;
        await _db.SaveChangesAsync();

        var series = (await Rankings()).Value!;
        series.Items.Should().ContainSingle().Which.ReadCount.Should().Be(2);
        var chapters = (await Rankings(type: "chapter")).Value!;
        chapters.Items.Should().ContainSingle().Which.ChapterId.Should().Be(ok.Id);
    }

    // ─── genre / ties / pagination / top ────────────────────────────────────

    [Fact]
    public async Task GenreFilter_AppliedBeforeRanking_UnknownGenreIsEmpty()
    {
        var a = AddSeries("Alpha", "Fantasy");
        var b = AddSeries("Beta", "Romance");
        AddViews(AddChapter(a, 1), 9, Week.Start!.Value);
        AddViews(AddChapter(b, 1), 2, Week.Start!.Value);

        var romance = (await Rankings(genre: "Romance")).Value!;
        romance.Items.Should().ContainSingle().Which.Should().Match<RankingEntryDto>(i => i.SeriesId == b.Id && i.Rank == 1);
        romance.Items[0].Genres.Should().Equal("Romance");
        romance.TotalCount.Should().Be(1);

        var none = (await Rankings(genre: "Không-có")).Value!;
        none.Items.Should().BeEmpty();
        none.TotalCount.Should().Be(0);
    }

    [Fact]
    public async Task Ties_AreBrokenStablyByTitleThenId()
    {
        var z = AddSeries("Zeta");
        var a = AddSeries("alpha");
        var m = AddSeries("Mu");
        foreach (var s in new[] { z, a, m }) AddViews(AddChapter(s, 1), 2, Week.Start!.Value);

        var first = (await Rankings()).Value!.Items.Select(i => i.SeriesTitle).ToList();
        var second = (await Rankings()).Value!.Items.Select(i => i.SeriesTitle).ToList();

        first.Should().Equal("alpha", "Mu", "Zeta");
        second.Should().Equal(first);
    }

    [Fact]
    public async Task Pagination_RanksAssignedBeforePaging_TotalIsAccurate()
    {
        for (var i = 1; i <= 5; i++) AddViews(AddChapter(AddSeries($"S{i}"), 1), 10 - i, Week.Start!.Value);

        var page2 = (await Rankings(page: 2, pageSize: 2)).Value!;
        page2.Items.Select(i => (i.SeriesTitle, i.Rank)).Should().Equal(("S3", 3), ("S4", 4));
        page2.TotalCount.Should().Be(5);
        page2.TotalPages.Should().Be(3);

        (await Rankings(page: 4, pageSize: 2)).Value!.Items.Should().BeEmpty();
        (await Rankings(pageSize: 500)).Value!.PageSize.Should().Be(RankingLimits.MaxPageSize);
    }

    [Fact]
    public async Task Top_ReusesListValues_AndReturnsFewerThanThree()
    {
        AddViews(AddChapter(AddSeries("Alpha"), 1), 5, Week.Start!.Value);
        AddViews(AddChapter(AddSeries("Beta"), 1), 3, Week.Start!.Value);

        var top = (await new GetCatalogRankingsQueryHandler(_db).Handle(
            new GetCatalogRankingsQuery(PageIndex: 1, PageSize: 3, MaxPageSize: RankingLimits.MaxTopLimit), default)).Value!;
        var list = (await Rankings()).Value!;

        top.Items.Should().HaveCount(2);
        top.Items.Should().BeEquivalentTo(list.Items, o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task MissingCover_IsNull_RealCoverHasUrl()
    {
        var withCover = AddSeries("Alpha", cover: new string('a', 64));
        var noCover = AddSeries("Beta");
        AddViews(AddChapter(withCover, 1), 2, Week.Start!.Value);
        AddViews(AddChapter(noCover, 1), 1, Week.Start!.Value);

        var items = (await Rankings()).Value!.Items;
        items[0].SeriesCoverUrl.Should().StartWith($"/api/catalog/series/{withCover.Id}/cover");
        items[1].SeriesCoverUrl.Should().BeNull();
        (await Rankings(type: "chapter")).Value!.Items.Should().OnlyContain(i => i.ChapterCoverUrl == null);
    }

    [Fact]
    public async Task NoReads_ReturnsEmptyNotFabricated()
    {
        AddChapter(AddSeries("Alpha"), 1);

        var page = (await Rankings()).Value!;
        page.Items.Should().BeEmpty();
        page.TotalCount.Should().Be(0);
        page.TotalPages.Should().Be(0);
    }

    // ─── movement ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Movement_UpDownUnchangedNew_AgainstPreviousEquivalentPeriod()
    {
        HistoryMarker(Week.PreviousStart!.Value.AddDays(-1));
        var alpha = AddChapter(AddSeries("Alpha"), 1);
        var beta = AddChapter(AddSeries("Beta"), 1);
        var gamma = AddChapter(AddSeries("Gamma"), 1);
        var zeta = AddChapter(AddSeries("Zeta"), 1);
        var prev = Week.PreviousStart!.Value;
        AddViews(alpha, 5, prev); AddViews(beta, 3, prev); AddViews(gamma, 1, prev);
        var cur = Week.Start!.Value;
        AddViews(beta, 6, cur); AddViews(alpha, 4, cur); AddViews(gamma, 1, cur); AddViews(zeta, 1, cur);

        var page = (await Rankings(period: "week")).Value!;

        page.MovementAvailable.Should().BeTrue();
        page.Items.Select(i => (i.SeriesTitle, i.Movement.State, i.Movement.PreviousRank, i.Movement.Delta)).Should().Equal(
            ("Beta", "UP", 2, 1),
            ("Alpha", "DOWN", 1, -1),
            ("Gamma", "UNCHANGED", 3, 0),
            ("Zeta", "NEW", null, null));
    }

    [Fact]
    public async Task Movement_UnavailableWithoutHistory_NeverZero()
    {
        AddViews(AddChapter(AddSeries("Alpha"), 1), 2, Week.Start!.Value); // lượt đầu tiên nằm trong kỳ hiện tại

        var page = (await Rankings(period: "week")).Value!;

        page.MovementAvailable.Should().BeFalse();
        page.MovementUnavailableReason.Should().Be(RankingUnavailableReasons.InsufficientHistory);
        page.Items.Should().OnlyContain(i => i.Movement.State == "UNAVAILABLE" && i.Movement.Delta == null && i.Movement.PreviousRank == null);
    }

    [Fact]
    public async Task Movement_AllTimeIsAlwaysUnavailable()
    {
        HistoryMarker(_now.AddYears(-2));
        AddViews(AddChapter(AddSeries("Alpha"), 1), 2, _now.AddDays(-400));

        var page = (await Rankings(period: "all")).Value!;

        page.MovementUnavailableReason.Should().Be(RankingUnavailableReasons.AllTimeNoSnapshot);
        page.Items.Single().Movement.State.Should().Be("UNAVAILABLE");
        page.PeriodStart.Should().BeNull();
    }

    // ─── validation ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData("likes")]
    [InlineData("follows")]
    [InlineData("ratings")]
    public async Task UnsupportedMetric_ReturnsDistinctCode(string metric)
    {
        var r = await Rankings(metric: metric);
        r.IsSuccess.Should().BeFalse();
        r.ErrorCode.Should().Be(RankingErrorCodes.MetricUnsupported);
    }

    [Theory]
    [InlineData("author", null, null, 1, 20)]
    [InlineData(null, "year", null, 1, 20)]
    [InlineData(null, null, "clicks", 1, 20)]
    [InlineData(null, null, null, 0, 20)]
    [InlineData(null, null, null, 1, 0)]
    public async Task InvalidParameters_ReturnValidationFailed(string? type, string? period, string? metric, int page, int pageSize)
    {
        var r = await Rankings(type, period, metric, page: page, pageSize: pageSize);
        r.IsSuccess.Should().BeFalse();
        r.ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task TopLimitBelowOne_NamesLimitInMessage()
    {
        var r = await new GetCatalogRankingsQueryHandler(_db).Handle(
            new GetCatalogRankingsQuery(PageSize: 0, MaxPageSize: RankingLimits.MaxTopLimit, PageSizeParameter: "limit"), default);
        r.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        r.ErrorMessage.Should().StartWith("limit ");
    }

    [Fact]
    public async Task Parameters_AreCaseInsensitive_DefaultsAreSeriesWeekViews()
    {
        var page = (await Rankings("SERIES", "Week", "Views")).Value!;
        page.Should().Match<RankingPageDto>(p => p.RankingType == "series" && p.Period == "week" && p.Metric == "views");
        var defaults = (await Rankings()).Value!;
        defaults.Period.Should().Be("week");
        defaults.TimeZone.Should().Be(BusinessClock.TimeZoneId);
    }

    // ─── trending ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Trending_ZeroBaseline_Percent_Threshold()
    {
        HistoryMarker(_now.AddDays(-20));
        var fresh = AddChapter(AddSeries("Fresh"), 1);   // 0 → 4: zero baseline, không có %
        var growing = AddChapter(AddSeries("Growing"), 1); // 2 → 5: +3, +150%
        var tiny = AddChapter(AddSeries("Tiny"), 1);     // 0 → 2: dưới ngưỡng
        var falling = AddChapter(AddSeries("Falling"), 1); // 6 → 4: giảm
        AddViews(fresh, 4, _now.AddHours(-1));
        AddViews(growing, 2, _now.AddDays(-10)); AddViews(growing, 5, _now.AddHours(-1));
        AddViews(tiny, 2, _now.AddHours(-1));
        AddViews(falling, 6, _now.AddDays(-10)); AddViews(falling, 4, _now.AddHours(-1));

        var r = (await new GetTrendingSeriesQueryHandler(_db).Handle(new GetTrendingSeriesQuery(), default)).Value!;

        r.Available.Should().BeTrue();
        r.Items.Select(i => (i.SeriesTitle, i.Rank, i.CurrentReads, i.PreviousReads, i.Growth, i.GrowthPercent, i.ZeroBaseline))
            .Should().Equal(("Fresh", 1, 4L, 0L, 4L, (double?)null, true), ("Growing", 2, 5L, 2L, 3L, 150.0, false));
    }

    [Fact]
    public async Task Trending_InsufficientHistory_IsUnavailableAndEmpty()
    {
        AddViews(AddChapter(AddSeries("Fresh"), 1), 9, _now.AddHours(-1));

        var r = (await new GetTrendingSeriesQueryHandler(_db).Handle(new GetTrendingSeriesQuery(), default)).Value!;

        r.Available.Should().BeFalse();
        r.UnavailableReason.Should().Be(RankingUnavailableReasons.InsufficientHistory);
        r.Items.Should().BeEmpty();
    }

    // ─── overview ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Overview_CoversWholeFilteredScope()
    {
        HistoryMarker(Week.PreviousStart!.Value.AddDays(-1));
        var a = AddSeries("Alpha", "Fantasy");
        var a1 = AddChapter(a, 1); var a2 = AddChapter(a, 2);
        var b1 = AddChapter(AddSeries("Beta", "Fantasy"), 1);
        AddChapter(AddSeries("Gamma", "Fantasy"), 1);                // công khai, chưa ai đọc
        AddViews(AddChapter(AddSeries("Other", "Romance"), 1), 50, Week.Start!.Value);
        AddViews(a1, 2, Week.PreviousStart!.Value);
        AddViews(b1, 5, Week.PreviousStart!.Value);
        AddViews(a1, 4, Week.Start!.Value); AddViews(a2, 3, Week.Start!.Value); AddViews(b1, 1, Week.Start!.Value);

        var o = (await new GetCatalogRankingOverviewQueryHandler(_db)
            .Handle(new GetCatalogRankingOverviewQuery("week", null, "Fantasy"), default)).Value!;

        o.IsPlatformWide.Should().BeFalse();
        o.TotalReads.Should().Be(8);
        o.EligibleSeriesCount.Should().Be(3);
        o.EligibleChapterCount.Should().Be(4);
        o.RankedSeriesCount.Should().Be(2);
        o.RankedChapterCount.Should().Be(3);
        o.SeriesMovingUpCount.Should().Be(1);  // Alpha 2→1
        o.SeriesNewCount.Should().Be(0);
        o.ChapterNewCount.Should().Be(1);      // a2

        var all = (await new GetCatalogRankingOverviewQueryHandler(_db)
            .Handle(new GetCatalogRankingOverviewQuery("all"), default)).Value!;
        all.IsPlatformWide.Should().BeTrue();
        all.SeriesMovingUpCount.Should().BeNull();
        all.SeriesNewCount.Should().BeNull();
    }

    // ─── recently released / genres ─────────────────────────────────────────

    [Fact]
    public async Task RecentlyReleased_OneRowPerSeries_LatestPublicChapter_NewestFirst()
    {
        var a = AddSeries("Alpha");
        AddChapter(a, 1, publishedAt: _now.AddDays(-5));
        var a2 = AddChapter(a, 2, publishedAt: _now.AddDays(-1));
        AddChapter(a, 3, publishedAt: _now.AddDays(2));  // đã hẹn giờ, chưa công khai
        AddChapter(a, 4, published: false);              // nháp
        var b = AddSeries("Beta");
        var b1 = AddChapter(b, 1, publishedAt: _now.AddDays(-3));
        AddChapter(AddSeries("Draft only"), 1, published: false);

        var items = (await new GetRecentlyReleasedQueryHandler(_db).Handle(new GetRecentlyReleasedQuery(), default)).Value!;

        items.Select(i => (i.SeriesId, i.LatestChapter.ChapterId)).Should().Equal((a.Id, a2.Id), (b.Id, b1.Id));
    }

    [Fact]
    public async Task CoProducedSeries_CarriesOriginAuthorName_InEveryRankingList()
    {
        var writer = PanelForge.Domain.Entities.Identity.User.Create("origin@test.com", "Lan Nguyên Tác");
        _db.Users.Add(writer);
        var source = DomainSeries.Create(Guid.NewGuid(), "Bến đò", ReadingDirection.RightToLeft, "Synopsis", "Fantasy");
        var co = DomainSeries.CreateCoProduced(source, _studio.Id, writer.Id, source.ReadingDirection);
        _db.Series.Add(co);
        _db.SaveChanges();
        HistoryMarker(_now.AddDays(-30));
        var ch = AddChapter(co, 1, publishedAt: _now.AddDays(-1));
        AddViews(ch, 3, _now.AddHours(-2));
        AddViews(AddChapter(AddSeries("Studio riêng"), 1, publishedAt: _now.AddDays(-2)), 1, _now.AddHours(-2));

        var series = (await Rankings()).Value!.Items;
        series.Single(e => e.SeriesId == co.Id).OriginAuthorName.Should().Be("Lan Nguyên Tác");
        series.Single(e => e.SeriesId != co.Id).OriginAuthorName.Should().BeNull();
        (await Rankings(type: "chapter")).Value!.Items.Single(e => e.SeriesId == co.Id).OriginAuthorName.Should().Be("Lan Nguyên Tác");
        var recent = (await new GetRecentlyReleasedQueryHandler(_db).Handle(new GetRecentlyReleasedQuery(), default)).Value!;
        recent.Single(i => i.SeriesId == co.Id).OriginAuthorName.Should().Be("Lan Nguyên Tác");
    }

    [Fact]
    public async Task Genres_OnlyFromPublicSeries_WithCounts()
    {
        AddChapter(AddSeries("A", "Fantasy"), 1);
        AddChapter(AddSeries("B", "Fantasy"), 1);
        AddChapter(AddSeries("C", "Romance"), 1);
        AddChapter(AddSeries("D", "Horror"), 1, published: false);

        var genres = (await new GetCatalogGenresQueryHandler(_db).Handle(new GetCatalogGenresQuery(), default)).Value!;

        genres.Select(g => (g.Id, g.SeriesCount)).Should().Equal(("Fantasy", 2), ("Romance", 1));
    }

    [Fact]
    public async Task Capabilities_ReportSupportedAndUnsupportedMetrics()
    {
        var c = (await new GetRankingCapabilitiesQueryHandler(_db).Handle(new GetRankingCapabilitiesQuery(), default)).Value!;

        c.Metrics.Should().Contain(m => m.Metric == "views" && m.Supported);
        c.Metrics.Where(m => !m.Supported).Select(m => m.Metric).Should().BeEquivalentTo("likes", "follows", "ratings");
        c.HistoryStartsAt.Should().BeNull();
        c.AllTimeMovementSupported.Should().BeFalse();
    }

    // ─── view tracking concurrency ──────────────────────────────────────────

    [Fact]
    public async Task ConcurrentViewsFromSameReader_AreRecordedOnce()
    {
        var c = AddChapter(AddSeries("Alpha"), 1);
        TestEditions.Monetize(_db, c.Id, isPaid: false);
        await _db.SaveChangesAsync();
        var reader = Guid.NewGuid();

        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
        {
            await using var db = InMemoryDb.Create(databaseName: _dbName);
            return await new RecordChapterViewCommandHandler(db, new FakeCurrentUser(reader))
                .Handle(new RecordChapterViewCommand(c.Id, "10.0.0.1"), default);
        })));

        results.Count(r => r.Value).Should().Be(1);
        await using var check = InMemoryDb.Create(databaseName: _dbName);
        (await check.ChapterViews.CountAsync(v => v.ChapterId == c.Id)).Should().Be(1);
    }
}

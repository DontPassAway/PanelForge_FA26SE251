using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Readership;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Readership;

/// <summary>BR-32 / RDR-01..04, RDR-06: beacon đọc → phiên → bảng tổng hợp, đánh giá chương, Dashboard 360°.</summary>
public class ReadershipTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly StudioWorkspace _studio;
    private readonly DomainSeries _series;
    private readonly Chapter _ch1;
    private readonly Chapter _ch2;
    private readonly Chapter _draft;

    public ReadershipTests()
    {
        _studio = StudioWorkspace.Create("Studio Moon", Guid.NewGuid());
        _db.StudioWorkspaces.Add(_studio);
        _series = DomainSeries.Create(_studio.Id, "Moon Blade", ReadingDirection.RightToLeft, "Synopsis", "Fantasy");
        _db.Series.Add(_series);
        _ch1 = Chapter.Create(_series.Id, 1, "Một");
        _ch2 = Chapter.Create(_series.Id, 2, "Hai");
        _draft = Chapter.Create(_series.Id, 3, "Nháp");
        Publish(_ch1);
        Publish(_ch2);
        _db.Chapters.AddRange(_ch1, _ch2, _draft);
        TestEditions.Monetize(_db, _ch1.Id, isPaid: false);
        TestEditions.Monetize(_db, _ch2.Id, isPaid: true, priceVnd: 10000m);
        _db.SaveChanges();
    }

    private static void Publish(Chapter c)
    {
        typeof(Chapter).GetProperty(nameof(Chapter.Status))!.SetValue(c, ChapterStatus.HandedOffAndPublished);
        typeof(Chapter).GetProperty(nameof(Chapter.PublishedAt))!.SetValue(c, DateTime.UtcNow.AddDays(-2));
    }

    private static ReadHeartbeat Beat(Guid chapterId, string session, int page, int dwell, bool done = false,
        string platform = ReaderPlatforms.Web, string lang = "vi", string viewer = "u:a", DateTime? at = null) =>
        new(chapterId, session, viewer, lang, platform, page, dwell, done, at ?? DateTime.UtcNow);

    private Task<int> Flush(params ReadHeartbeat[] beats) =>
        new FlushReadHeartbeatsCommandHandler(_db).Handle(new FlushReadHeartbeatsCommand(beats), default);

    [Fact]
    public async Task Heartbeat_IsQueuedNotWritten_AndInvalidInputRejected()
    {
        var buffer = new ReadHeartbeatBuffer();
        var handler = new RecordReadHeartbeatCommandHandler(buffer, new FakeCurrentUser(Guid.NewGuid()));

        (await handler.Handle(new(_ch1.Id, new("s1", 2, 30, false, "mobile", "vi"), "10.0.0.1"), default))
            .Value.Should().BeTrue();
        (await handler.Handle(new(_ch1.Id, new("", 0, 0, false, null, null), "10.0.0.1"), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await handler.Handle(new(_ch1.Id, new("s2", -1, 0, false, null, null), "10.0.0.1"), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await handler.Handle(new(_ch1.Id, new("s3", 0, 0, false, null, "jp"), "10.0.0.1"), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);

        (await _db.ChapterReadSessions.CountAsync()).Should().Be(0, "request không ghi DB");
        var queued = buffer.Drain(10);
        queued.Should().ContainSingle();
        queued[0].Platform.Should().Be(ReaderPlatforms.Mobile);
        queued[0].ViewerKey.Should().StartWith("u:");
    }

    [Fact]
    public async Task Flush_MergesBeatsPerSession_KeepsMaxDwellAndCompletion_DropsInvalid()
    {
        var sessions = await Flush(
            Beat(_ch1.Id, "s1", 0, 15),
            Beat(_ch1.Id, "s1", 4, 45, done: true),
            Beat(_ch1.Id, "s1", 2, 30), // beacon đến trễ không kéo lùi số liệu
            Beat(_ch1.Id, "s2", 1, 20, platform: ReaderPlatforms.Mobile, viewer: "u:b"),
            Beat(_draft.Id, "s3", 0, 10),               // chương chưa phát hành
            Beat(_ch1.Id, "s4", 0, 10, lang: "en"));    // ấn bản en chưa phát hành

        sessions.Should().Be(2);
        var s1 = await _db.ChapterReadSessions.SingleAsync(s => s.SessionKey == "s1");
        s1.DwellSeconds.Should().Be(45);
        s1.MaxPageIndex.Should().Be(4);
        s1.Completed.Should().BeTrue();

        await Flush(Beat(_ch1.Id, "s1", 5, 60));
        (await _db.ChapterReadSessions.CountAsync()).Should().Be(2, "phiên cũ được cập nhật, không tạo trùng");
        (await _db.ChapterReadSessions.SingleAsync(s => s.SessionKey == "s1")).DwellSeconds.Should().Be(60);

        var metric = await _db.ChapterReadershipMetrics.SingleAsync();
        metric.ChapterId.Should().Be(_ch1.Id);
        metric.LanguageCode.Should().Be("vi");
        metric.TrackedSessions.Should().Be(2);
        metric.CompletedReads.Should().Be(1);
        metric.CompletionRate.Should().Be(50m);
        metric.AvgReadingTimeSeconds.Should().Be(40); // (60 + 20) / 2
        metric.WebViews.Should().Be(1);
        metric.MobileViews.Should().Be(1);
    }

    [Fact]
    public void Session_ClampsDwellToCeiling()
    {
        var s = ChapterReadSession.Start(_ch1.Id, _series.Id, "s", "u:a", "vi", "web", DateTime.UtcNow);
        s.Apply(0, int.MaxValue, false, DateTime.UtcNow);
        s.DwellSeconds.Should().Be(ChapterReadSession.MaxDwellSeconds);
    }

    [Fact]
    public async Task RateChapter_OneRatingPerReader_EditableAndReflectedInMetrics()
    {
        var reader = Guid.NewGuid();
        var other = Guid.NewGuid();
        var handler = new RateChapterCommandHandler(_db);

        (await handler.Handle(new(_ch1.Id, reader, 5, "vi"), default)).IsSuccess.Should().BeTrue();
        (await handler.Handle(new(_ch1.Id, other, 2, "vi"), default)).IsSuccess.Should().BeTrue();
        var edited = await handler.Handle(new(_ch1.Id, reader, 3, "vi"), default);

        edited.Value!.RatingCount.Should().Be(2);
        edited.Value.RatingAverage.Should().Be(2.5);
        edited.Value.MyRating.Should().Be(3);
        (await _db.ChapterRatings.CountAsync()).Should().Be(2);

        var metric = await _db.ChapterReadershipMetrics.SingleAsync(m => m.ChapterId == _ch1.Id);
        metric.TotalRatings.Should().Be(2);
        metric.RatingScore.Should().Be(2.5m);

        (await handler.Handle(new(_ch1.Id, reader, 6, "vi"), default)).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await handler.Handle(new(_draft.Id, reader, 4, "vi"), default)).ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        (await handler.Handle(new(_ch1.Id, reader, 4, "en"), default)).ErrorCode.Should().Be(ResultErrorCodes.EditionNotPublished);

        var anonymous = await new GetChapterRatingQueryHandler(_db).Handle(new(_ch1.Id, null), default);
        anonymous.Value!.MyRating.Should().BeNull();
        anonymous.Value.RatingCount.Should().Be(2);
    }

    [Fact]
    public async Task Dashboard_ComputesCompletionTimePlatformRevenueAndRpm()
    {
        var now = DateTime.UtcNow;
        _db.ChapterViews.AddRange(
            ChapterView.Create(_ch1.Id, _series.Id, "u:a", now.AddHours(-1)),
            ChapterView.Create(_ch1.Id, _series.Id, "u:b", now.AddHours(-1)),
            ChapterView.Create(_ch2.Id, _series.Id, "u:a", now.AddHours(-1)),
            ChapterView.Create(_ch2.Id, _series.Id, "u:c", now.AddDays(-40)));
        _db.SeriesRatings.Add(SeriesRating.Create(_series.Id, Guid.NewGuid(), 4, "vi"));
        var unlock = PaymentTransaction.Create(Guid.NewGuid(), "PF1", PaymentTransactionType.ChapterUnlock, 10000m, "",
            "970422", "0001", "PF", _studio.Id, _series.Id, _ch2.Id, "vi");
        unlock.Approve(null, now.AddHours(-1));
        _db.PaymentTransactions.Add(unlock);
        await _db.SaveChangesAsync();
        await Flush(
            Beat(_ch1.Id, "s1", 5, 120, done: true),
            Beat(_ch1.Id, "s2", 1, 60, platform: ReaderPlatforms.Mobile, viewer: "u:b"),
            Beat(_ch2.Id, "s3", 3, 90, done: true, platform: ReaderPlatforms.Mobile));

        var all = (await Query(new(_studio.Id))).Value!;
        all.Totals.Views.Should().Be(4);
        all.Totals.UniqueReaders.Should().Be(3);
        all.Totals.TrackedSessions.Should().Be(3);
        all.Totals.CompletedReads.Should().Be(2);
        all.Totals.CompletionRate.Should().Be(66.67);
        all.Totals.AvgReadingTimeSeconds.Should().Be(90);
        all.Totals.MobileSessions.Should().Be(2);
        all.Totals.WebShare.Should().Be(33.33);
        all.Totals.Unlocks.Should().Be(1);
        all.Totals.RevenueVnd.Should().Be(10000m);
        all.Totals.Rpm.Should().Be(2_500_000m); // 10.000đ / 4 lượt × 1000
        all.Totals.RatingAverage.Should().Be(4);
        all.ByLanguage.Should().ContainSingle(l => l.Language == "vi");

        var chapter2 = all.Series.Single().Chapters.Single(c => c.ChapterId == _ch2.Id);
        chapter2.Stats.Views.Should().Be(2);
        chapter2.Stats.CompletionRate.Should().Be(100);

        var lastWeek = (await Query(new(_studio.Id, From: now.AddDays(-7), To: now.AddMinutes(1)))).Value!;
        lastWeek.Totals.Views.Should().Be(3, "lượt xem 40 ngày trước nằm ngoài kỳ");

        var en = (await Query(new(_studio.Id, Language: "en"))).Value!;
        en.Totals.Views.Should().Be(0);
        en.Totals.RevenueVnd.Should().Be(0);
    }

    [Fact]
    public async Task Dashboard_RejectsForeignSeriesAndBadInput()
    {
        (await Query(new(_studio.Id, SeriesId: Guid.NewGuid()))).ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        (await Query(new(Guid.NewGuid(), SeriesId: _series.Id))).ErrorCode.Should().Be(ResultErrorCodes.NotFound,
            "bộ truyện của Studio khác không lộ qua Studio này");
        (await Query(new(_studio.Id, Language: "jp"))).ErrorCode.Should().Be(ResultErrorCodes.Validation);
        var now = DateTime.UtcNow;
        (await Query(new(_studio.Id, From: now, To: now.AddDays(-1)))).ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    private Task<Result<ReadershipDashboardDto>> Query(GetReadershipDashboardQuery q) =>
        new GetReadershipDashboardQueryHandler(_db).Handle(q, default);
}

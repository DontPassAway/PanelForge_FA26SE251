using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Notifications.Queries.GetMyNotifications;
using PanelForge.Application.Features.Notifications.Reader;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Notifications;

/// <summary>TASK-43: thông báo cho độc giả (Tập mới, Ví, hệ thống), tùy chọn M18 và push.</summary>
public class ReaderNotificationTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly DomainSeries _series;
    private readonly Guid _reader = Guid.NewGuid();
    private readonly DateTime _t0;

    public ReaderNotificationTests()
    {
        var studio = StudioWorkspace.Create("Studio", Guid.NewGuid());
        _db.StudioWorkspaces.Add(studio);
        _series = DomainSeries.Create(studio.Id, "Rồng Giấy", ReadingDirection.LeftToRight);
        _db.Series.Add(_series);
        _db.ReaderLibraryItems.Add(ReaderLibraryItem.Create(_reader, _series.Id, ReaderLibraryList.Following));
        _db.SaveChanges();
        _t0 = DateTime.UtcNow; // lúc theo dõi (CreatedAt do SaveChanges ghi)
    }

    private Chapter AddChapter(decimal number, DateTime publishedAt)
    {
        var chapter = Chapter.Create(_series.Id, number, $"Chương {number}");
        typeof(Chapter).GetProperty(nameof(Chapter.Status))!.SetValue(chapter, ChapterStatus.HandedOffAndPublished);
        typeof(Chapter).GetProperty(nameof(Chapter.PublishedAt))!.SetValue(chapter, publishedAt);
        _db.Chapters.Add(chapter);
        _db.SaveChanges();
        return chapter;
    }

    private Task<int> SendNewEpisodes(DateTime now) =>
        new SendNewEpisodeNotificationsCommandHandler(_db).Handle(new SendNewEpisodeNotificationsCommand(now), default);

    private List<Notification> Inbox(Guid userId) =>
        _db.Notifications.IgnoreQueryFilters().Where(n => n.UserId == userId).ToList();

    // ─── Tập mới ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task NewEpisode_NotifiesFollowerOnce_AfterTheChapterGoesLive()
    {
        var chapter = AddChapter(3, _t0.AddHours(1)); // hẹn giờ phát hành

        (await SendNewEpisodes(_t0.AddMinutes(30))).Should().Be(0, "chưa tới giờ phát hành");
        (await SendNewEpisodes(_t0.AddHours(2))).Should().Be(1);
        (await SendNewEpisodes(_t0.AddHours(3))).Should().Be(0, "mỗi chương chỉ báo một lần");

        var n = Inbox(_reader).Should().ContainSingle().Subject;
        n.Type.Should().Be(NotificationType.NewEpisode);
        n.SeriesId.Should().Be(_series.Id);
        n.ChapterId.Should().Be(chapter.Id);
        n.Language.Should().Be("vi");
        n.Title.Should().Be("Rồng Giấy");
        n.Message.Should().Be("Tập 3: Chương 3 đã lên.");
    }

    [Fact]
    public async Task NewEpisode_SkipsChaptersReleasedBeforeFollowing_AndOldOnes()
    {
        AddChapter(1, _t0.AddHours(-1));
        (await SendNewEpisodes(_t0.AddHours(1))).Should().Be(0);

        AddChapter(2, _t0.AddHours(1));
        (await SendNewEpisodes(_t0.AddDays(4))).Should().Be(0, "quá khoảng nhìn lại 3 ngày");
    }

    [Fact]
    public async Task NewEpisode_RespectsPreferenceAndMutedSeries()
    {
        var pref = ReaderNotificationPreference.Create(_reader);
        pref.Update(true, true, true, null, null, null, [_series.Id]);
        _db.ReaderNotificationPreferences.Add(pref);
        _db.SaveChanges();
        AddChapter(1, _t0.AddHours(1));

        (await SendNewEpisodes(_t0.AddHours(2))).Should().Be(0, "bộ này đã tắt thông báo");

        pref.Update(false, true, true, null, null, null, []);
        _db.SaveChanges();
        (await SendNewEpisodes(_t0.AddHours(2))).Should().Be(0, "đã tắt nhóm Tập mới");
    }

    [Fact]
    public async Task NewEpisode_UsesTheLanguageTheReaderReads()
    {
        var progress = ReaderReadingProgress.Create(_reader, _series.Id);
        progress.Apply(Guid.NewGuid(), 1, 1, 10, "en", DateTime.UtcNow);
        _db.ReaderReadingProgress.Add(progress);
        var chapter = AddChapter(5, _t0.AddHours(1));

        (await SendNewEpisodes(_t0.AddHours(2))).Should().Be(0, "bản tiếng Anh chưa lên");

        var en = ChapterEdition.Create(chapter.Id, "en", EditionStatus.Published);
        typeof(ChapterEdition).GetProperty(nameof(ChapterEdition.PublishedAt))!.SetValue(en, _t0.AddHours(3));
        _db.ChapterEditions.Add(en);
        _db.SaveChanges();

        (await SendNewEpisodes(_t0.AddHours(4))).Should().Be(1);
        Inbox(_reader).Single().Language.Should().Be("en");
    }

    // ─── Ví ──────────────────────────────────────────────────────────────────

    private PaymentTransaction Topup(string code, decimal amount = 50_000m) =>
        PaymentTransaction.Create(_reader, code, PaymentTransactionType.Topup, amount, "https://img.vietqr.io/x.png", "970422", "0123", "PANELFORGE");

    [Fact]
    public void Wallet_NotificationsCarryOrderCodeAndAmount()
    {
        var tx = Topup("PF100");
        ReaderNotifications.ForWallet(tx).Should().BeNull("đơn còn chờ");

        tx.Approve(null);
        var n = ReaderNotifications.ForWallet(tx)!;
        n.Type.Should().Be(NotificationType.WalletTopupApproved);
        n.OrderCode.Should().Be("PF100");
        n.AmountVnd.Should().Be(50_000m);
        n.Message.Should().Contain("50.000đ");

        var unlock = PaymentTransaction.Create(_reader, "PF101", PaymentTransactionType.ChapterUnlock, 2_000m, "", "970422", "0123", "PANELFORGE");
        unlock.Approve(null);
        ReaderNotifications.ForWallet(unlock).Should().BeNull("chỉ đơn nạp / hoàn tiền vào Ví");
    }

    [Fact]
    public async Task StaleVietQrTopups_Expire_AndNotify()
    {
        var stale = Topup("PF200");
        var fresh = Topup("PF201");
        _db.PaymentTransactions.AddRange(stale, fresh);
        _db.SaveChanges();
        stale.CreatedAt = DateTime.UtcNow.AddMinutes(-20);
        _db.SaveChanges();

        var expired = await new ExpireStaleTopupsCommandHandler(_db).Handle(new ExpireStaleTopupsCommand(), default);

        expired.Should().Be(1);
        stale.Status.Should().Be(PaymentTransactionStatus.Expired);
        fresh.Status.Should().Be(PaymentTransactionStatus.Pending);
        var n = Inbox(_reader).Should().ContainSingle().Subject;
        n.Type.Should().Be(NotificationType.WalletTopupExpired);
        n.OrderCode.Should().Be("PF200");
    }

    [Fact]
    public async Task NotificationList_ExposesOrderCodeAndLanguage()
    {
        var chapter = AddChapter(1, _t0);
        _db.Notifications.Add(Notification.Create(_reader, NotificationType.WalletRefunded, "Hoàn", "Đã hoàn", orderCode: "REF1", amountVnd: 1000m));
        _db.Notifications.Add(Notification.Create(_reader, NotificationType.NewEpisode, "S", "Tập 1", chapterId: chapter.Id, seriesId: _series.Id, language: "EN"));
        _db.SaveChanges();

        var list = await new GetMyNotificationsQueryHandler(_db).Handle(new GetMyNotificationsQuery(_reader), default);

        list.Value!.Items.Should().Contain(i => i.OrderCode == "REF1" && i.AmountVnd == 1000m);
        list.Value.Items.Should().Contain(i => i.Language == "en");
    }

    // ─── Tùy chọn ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Preferences_DefaultToAllOn_AndRoundTrip()
    {
        var handlers = new ReaderNotificationPreferencesHandlers(_db);
        var initial = (await handlers.Handle(new GetMyNotificationPreferencesQuery(_reader), default)).Value!;
        initial.Should().BeEquivalentTo(new NotificationPreferencesDto(true, true, true, null, [], "Asia/Ho_Chi_Minh"));

        var wanted = new NotificationPreferencesDto(false, true, false, new QuietHoursDto("22:00", "07:00"), [_series.Id]);
        (await handlers.Handle(new UpdateMyNotificationPreferencesCommand(_reader, wanted), default)).IsSuccess.Should().BeTrue();

        var saved = (await handlers.Handle(new GetMyNotificationPreferencesQuery(_reader), default)).Value!;
        saved.Should().BeEquivalentTo(wanted);

        var bad = await handlers.Handle(new UpdateMyNotificationPreferencesCommand(_reader,
            wanted with { QuietHours = new QuietHoursDto("25:00", "07:00") }), default);
        bad.IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData(22 * 60, true)]
    [InlineData(3 * 60, true)]
    [InlineData(7 * 60, false)]
    [InlineData(12 * 60, false)]
    public void QuietHours_WrapPastMidnight(int minute, bool quiet)
    {
        var pref = ReaderNotificationPreference.Create(_reader);
        pref.Update(true, true, true, 22 * 60, 7 * 60, null, null);
        pref.IsQuietAt(minute).Should().Be(quiet);
    }

    // ─── Thiết bị + push ─────────────────────────────────────────────────────

    private sealed class FakeSender : IPushSender
    {
        public bool IsEnabled { get; set; } = true;
        public List<(IReadOnlyList<string> Tokens, PushMessage Message)> Sent { get; } = [];
        public HashSet<string> Dead { get; } = [];

        public Task<PushSendResult> SendAsync(IReadOnlyList<string> tokens, PushMessage message, CancellationToken ct)
        {
            Sent.Add((tokens, message));
            return Task.FromResult(new PushSendResult(tokens.Count(t => !Dead.Contains(t)), tokens.Where(Dead.Contains).ToList()));
        }
    }

    private Task<int> Dispatch(FakeSender sender, DateTime? now = null) =>
        new DispatchPushNotificationsCommandHandler(_db, sender, NullLogger<DispatchPushNotificationsCommandHandler>.Instance)
            .Handle(new DispatchPushNotificationsCommand(now), default);

    [Fact]
    public async Task Devices_RegisterMovesTokenToTheNewAccount_AndUnregisterOnlyOwnToken()
    {
        var handlers = new PushDeviceHandlers(_db);
        var other = Guid.NewGuid();
        (await handlers.Handle(new RegisterPushDeviceCommand(other, "tok-1", "android"), default)).IsSuccess.Should().BeTrue();
        (await handlers.Handle(new RegisterPushDeviceCommand(_reader, "tok-1", "ios"), default)).IsSuccess.Should().BeTrue();
        (await handlers.Handle(new RegisterPushDeviceCommand(_reader, "tok-2", "pager"), default)).IsSuccess.Should().BeFalse();

        var device = _db.PushDevices.Should().ContainSingle().Subject;
        device.UserId.Should().Be(_reader);
        device.Platform.Should().Be("ios");

        await handlers.Handle(new UnregisterPushDeviceCommand(other, "tok-1"), default);
        _db.PushDevices.Should().ContainSingle("người khác không gỡ được token của mình");
        await handlers.Handle(new UnregisterPushDeviceCommand(_reader, "tok-1"), default);
        _db.PushDevices.Should().BeEmpty();
    }

    [Fact]
    public async Task Push_IsSentOnce_WithDeepLinkData_AndDeadTokensAreRemoved()
    {
        _db.PushDevices.AddRange(PushDevice.Create(_reader, "live", "android"), PushDevice.Create(_reader, "dead", "android"));
        var n = Notification.Create(_reader, NotificationType.NewEpisode, "Rồng Giấy", "Tập 3 đã lên.",
            chapterId: Guid.NewGuid(), seriesId: _series.Id, language: "vi");
        _db.Notifications.Add(n);
        // Thông báo studio không gửi push.
        _db.Notifications.Add(Notification.Create(_reader, NotificationType.AssignmentAssigned, "Việc", "Việc mới"));
        _db.SaveChanges();
        var sender = new FakeSender { Dead = { "dead" } };

        (await Dispatch(sender)).Should().Be(1);
        (await Dispatch(sender)).Should().Be(0);

        var (tokens, message) = sender.Sent.Should().ContainSingle().Subject;
        tokens.Should().BeEquivalentTo("live", "dead");
        message.Data["seriesId"].Should().Be(_series.Id.ToString());
        message.Data["type"].Should().Be("NewEpisode");
        _db.PushDevices.Select(d => d.Token).Should().Equal("live");
    }

    [Fact]
    public async Task Push_RespectsCategoryQuietHoursAndAge()
    {
        _db.PushDevices.Add(PushDevice.Create(_reader, "live", "android"));
        var pref = ReaderNotificationPreference.Create(_reader);
        pref.Update(true, false, true, 0, 1439, "UTC", null); // gần như cả ngày yên lặng (UTC)
        _db.ReaderNotificationPreferences.Add(pref);
        var wallet = Notification.Create(_reader, NotificationType.WalletTopupApproved, "Nạp", "OK", orderCode: "PF1", amountVnd: 1m);
        var episode = Notification.Create(_reader, NotificationType.NewEpisode, "S", "Tập 1");
        _db.Notifications.AddRange(wallet, episode);
        _db.SaveChanges();
        var sender = new FakeSender();
        var noon = DateTime.UtcNow.Date.AddHours(12);

        await Dispatch(sender, noon);
        sender.Sent.Should().BeEmpty();
        wallet.PushHandledAt.Should().NotBeNull("nhóm Ví đã tắt: bỏ hẳn");
        episode.PushHandledAt.Should().BeNull("giờ yên lặng: để chu kỳ sau");

        pref.Update(true, false, true, null, null, "UTC", null);
        _db.SaveChanges();
        await Dispatch(sender, episode.CreatedAt.AddHours(13));
        sender.Sent.Should().BeEmpty("quá 12 giờ thì không gửi nữa");
        episode.PushHandledAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Push_DoesNothingWhenFirebaseIsNotConfigured()
    {
        _db.PushDevices.Add(PushDevice.Create(_reader, "live", "android"));
        var n = Notification.Create(_reader, NotificationType.SystemAnnouncement, "Bảo trì", "22:00 tối nay");
        _db.Notifications.Add(n);
        _db.SaveChanges();

        (await Dispatch(new FakeSender { IsEnabled = false })).Should().Be(0);
        n.PushHandledAt.Should().BeNull();
    }
}

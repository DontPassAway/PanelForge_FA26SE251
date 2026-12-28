using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PanelForge.Application.Features.Attention;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Attention;

/// <summary>SWS-D19: nhắc việc Warning/Info gom vào bản tin đầu ngày theo giờ Studio; Critical vẫn báo ngay.</summary>
public class AttentionDigestTests
{
    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById(StudioWorkspace.DefaultTimeZone);

    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _user = Guid.NewGuid();
    private readonly StudioWorkspace _studio = StudioWorkspace.Create("Studio", Guid.NewGuid());

    public AttentionDigestTests()
    {
        _db.StudioWorkspaces.Add(_studio);
        _db.SaveChanges();
    }

    // Thứ 6 8/1/2027, chủ nhật 10/1, thứ 2 11/1, giờ Việt Nam.
    private static DateTime Local(int day, int hour, int minute = 0) =>
        TimeZoneInfo.ConvertTimeToUtc(new DateTime(2027, 1, day, hour, minute, 0, DateTimeKind.Unspecified), Vietnam);

    private void AddEntries(int count, DateTime createdAt)
    {
        for (var i = 0; i < count; i++)
            _db.AttentionDigestEntries.Add(AttentionDigestEntry.Create(_studio.Id, _user, AttentionKind.ReviewQueueStale,
                $"Chương {i + 1}: ô chờ duyệt", "Mở hàng đợi duyệt.", null, null, createdAt.AddMinutes(i)));
        _db.SaveChanges();
    }

    private Task<int> Send(DateTime now) => new AttentionDigestSender(_db).SendDueAsync(now, default);

    private List<Notification> Digests() =>
        _db.Notifications.AsNoTracking().Where(n => n.Type == NotificationType.AttentionDigest).ToList();

    [Fact]
    public async Task ThreeWarnings_At0800_OneDigest_AllEntriesSent()
    {
        AddEntries(3, Local(8, 7));

        await Send(Local(8, 8));

        var digest = Digests().Should().ContainSingle().Subject;
        digest.UserId.Should().Be(_user);
        digest.Title.Should().Be("Việc cần xem hôm nay: 3 mục");
        digest.Message.Split('\n').Should().Equal("Chương 3: ô chờ duyệt", "Chương 2: ô chờ duyệt", "Chương 1: ô chờ duyệt");
        _db.AttentionDigestEntries.AsNoTracking().Should().OnlyContain(e => e.SentAt != null);
    }

    [Fact]
    public async Task Before0800_NothingSent()
    {
        AddEntries(3, Local(8, 7));

        await Send(Local(8, 7, 59));

        Digests().Should().BeEmpty();
        _db.AttentionDigestEntries.AsNoTracking().Should().OnlyContain(e => e.SentAt == null);
    }

    [Fact]
    public async Task RescanAt0815_DoesNotSendTwice()
    {
        AddEntries(3, Local(8, 7));
        await Send(Local(8, 8));
        AddEntries(1, Local(8, 8, 10));

        await Send(Local(8, 8, 15));

        Digests().Should().ContainSingle();
    }

    [Fact]
    public async Task MoreThanEightEntries_ListsNewestEight_ThenRemainder()
    {
        AddEntries(10, Local(8, 6));

        await Send(Local(8, 8));

        var lines = Digests().Single().Message.Split('\n');
        lines.Should().HaveCount(9);
        lines[0].Should().Be("Chương 10: ô chờ duyệt");
        lines[^1].Should().Be("Và 2 mục khác");
    }

    [Fact]
    public async Task Sunday_NotSent_MondayAt0800_Sent()
    {
        AddEntries(2, Local(10, 7));

        await Send(Local(10, 9));
        Digests().Should().BeEmpty();

        await Send(Local(11, 8));
        Digests().Should().ContainSingle().Which.Title.Should().Be("Việc cần xem hôm nay: 2 mục");
    }

    [Fact]
    public async Task Holiday_NotSent()
    {
        _db.StudioHolidays.Add(StudioHoliday.Create(_studio.Id, new DateOnly(2027, 1, 8), "Nghỉ bù"));
        AddEntries(1, Local(8, 7));

        await Send(Local(8, 9));

        Digests().Should().BeEmpty();
    }

    [Fact]
    public async Task Scan_CriticalNotifiesNow_WarningGoesToDigest()
    {
        var critical = Notification.Create(_user, NotificationType.ReviewLockHeld, "Khoá duyệt quá lâu", "Gỡ khoá.");
        var warning = Notification.Create(_user, NotificationType.ReviewQueueStale, "Ô chờ duyệt", "Mở hàng đợi.");
        var detector = new StubDetector(
            new(new(AttentionKind.ReviewLockHeld, "StageTask", Guid.NewGuid()), _studio.Id, null, null, AttentionSeverity.Critical, [critical]),
            new(new(AttentionKind.ReviewQueueStale, "Chapter", Guid.NewGuid()), _studio.Id, null, null, AttentionSeverity.Warning, [warning]));

        await new ScanAttentionItemsCommandHandler(_db, [detector], Options.Create(new AttentionOptions()))
            .Handle(new(Local(8, 7)), default);

        _db.Notifications.AsNoTracking().Select(n => n.Title).Should().Equal("Khoá duyệt quá lâu");
        var entry = _db.AttentionDigestEntries.AsNoTracking().Should().ContainSingle().Subject;
        (entry.UserId, entry.Title, entry.WorkspaceId, entry.SentAt).Should().Be((_user, "Ô chờ duyệt", _studio.Id, (DateTime?)null));
    }

    private sealed class StubDetector(params AttentionCandidate[] candidates) : IAttentionDetector
    {
        public IReadOnlyList<AttentionKind> Kinds => candidates.Select(c => c.Key.Kind).Distinct().ToList();
        public Task<IReadOnlyList<AttentionCandidate>> DetectAsync(AttentionScanContext ctx, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AttentionCandidate>>(candidates);
    }
}

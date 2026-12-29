using System.Reflection;
using PanelForge.Domain.Entities.Identity;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.API.Hubs;
using PanelForge.API.Services;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using Xunit;

namespace PanelForge.UnitTests.API;

/// <summary>
/// TASK-380 (UC-14): thông báo đẩy qua SignalR, polling giữ làm dự phòng. Hub chỉ báo "có thông báo mới" cho đúng
/// người nhận; tín hiệu đi ra sau khi lưu, lỗi gửi không làm hỏng việc lưu.
/// </summary>
public class NotificationHubTests
{
    [Fact]
    public void Hub_RequiresAuthentication()
    {
        typeof(NotificationHub).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(NotificationHub).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName && m.Name != nameof(Hub.OnConnectedAsync))
            .Should().BeEmpty("client không được tự chọn group của người khác");
    }

    [Fact]
    public async Task Connect_WithoutUserId_IsAborted()
    {
        await using var test = new SignalRTestContext();
        var connection = SignalRTestContext.Connection("guest", Guid.Empty);
        var hub = new NotificationHub(test.Subscriptions<NotificationHub>()) { Context = connection.Object };
        await hub.OnConnectedAsync();
        connection.Verify(c => c.Abort(), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublisherSendsToOwnAccountUntilAccountOrSessionIsRevoked(bool revokeSession)
    {
        await using var test = new SignalRTestContext();
        await using var db = test.OpenDatabase();
        var user = User.Create("artist@example.test", "Artist");
        var other = User.Create("editor@example.test", "Editor");
        var token = RefreshToken.Create(user.Id, "token-hash", DateTime.UtcNow.AddDays(1),
            lastActiveAt: DateTime.UtcNow.AddMinutes(-1));
        db.AddRange(user, other, token);
        await db.SaveChangesAsync();

        var subscriptions = test.Subscriptions<NotificationHub>();
        var connection = SignalRTestContext.Connection("artist", user.Id, token.SessionId);
        var otherConnection = SignalRTestContext.Connection("editor", other.Id);
        await new NotificationHub(subscriptions) { Context = connection.Object }.OnConnectedAsync();
        await new NotificationHub(subscriptions) { Context = otherConnection.Object }.OnConnectedAsync();

        var proxy = new Mock<IClientProxy>();
        var clients = new Mock<IHubClients>();
        clients.Setup(c => c.Clients(It.Is<IReadOnlyList<string>>(ids => ids.SequenceEqual(new[] { "artist" }))))
            .Returns(proxy.Object);
        var hub = new Mock<IHubContext<NotificationHub>>();
        hub.SetupGet(h => h.Clients).Returns(clients.Object);
        var publisher = new NotificationSignalPublisher(hub.Object, subscriptions);

        await publisher.NotifyAsync([user.Id, user.Id]);
        (await db.RefreshTokens.AsNoTracking().SingleAsync()).LastActiveAt.Should().Be(token.LastActiveAt);
        if (revokeSession) token.Revoke(); else user.Deactivate();
        await db.SaveChangesAsync();
        await publisher.NotifyAsync([user.Id]);

        connection.Verify(c => c.Abort(), Times.Once);
        otherConnection.Verify(c => c.Abort(), Times.Never);
        proxy.Verify(p => p.SendCoreAsync(NotificationHub.ChangedEvent, It.Is<object?[]>(args => args.Length == 0),
            It.Is<CancellationToken>(t => t.CanBeCanceled)), Times.Once);
    }

    [Fact]
    public async Task SaveNotifications_SignalsEachRecipientOnce()
    {
        var signal = new RecordingSignal();
        await using var db = NewDb(signal);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        db.Notifications.Add(NewNotification(a));
        db.Notifications.Add(NewNotification(a));
        db.Notifications.Add(NewNotification(b));

        await db.SaveChangesAsync();

        signal.Calls.Should().ContainSingle().Which.Should().BeEquivalentTo([a, b]);
    }

    [Fact]
    public async Task SaveWithoutNewNotifications_DoesNotSignal()
    {
        var signal = new RecordingSignal();
        await using var db = NewDb(signal);
        var n = NewNotification(Guid.NewGuid());
        db.Notifications.Add(n);
        await db.SaveChangesAsync();
        signal.Calls.Clear();

        n.MarkRead();
        await db.SaveChangesAsync();

        signal.Calls.Should().BeEmpty("đánh dấu đã đọc không phải thông báo mới");
    }

    [Fact]
    public async Task SignalFailure_DoesNotFailSave()
    {
        var signal = new Mock<INotificationSignal>();
        signal.Setup(s => s.NotifyAsync(It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("hub down"));
        await using var db = NewDb(signal.Object);
        var userId = Guid.NewGuid();
        db.Notifications.Add(NewNotification(userId));

        var act = () => db.SaveChangesAsync();

        await act.Should().NotThrowAsync();
        (await db.Notifications.CountAsync(n => n.UserId == userId)).Should().Be(1);
    }

    private static Notification NewNotification(Guid userId) =>
        Notification.Create(userId, NotificationType.ConceptCommentAdded, "Có góp ý mới", "Mắt cần thêm tia sáng");

    private static PanelForgeDbContext NewDb(INotificationSignal signal) =>
        new(new DbContextOptionsBuilder<PanelForgeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            currentUser: null, notificationSignal: signal);

    private sealed class RecordingSignal : INotificationSignal
    {
        public List<IReadOnlyCollection<Guid>> Calls { get; } = [];

        public Task NotifyAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default)
        {
            Calls.Add(userIds);
            return Task.CompletedTask;
        }
    }
}

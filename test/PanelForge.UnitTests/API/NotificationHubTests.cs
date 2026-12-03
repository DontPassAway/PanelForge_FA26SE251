using System.Reflection;
using System.Security.Claims;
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
    public async Task Connect_JoinsOwnUserGroupOnly()
    {
        var userId = Guid.NewGuid();
        var (hub, groups, context) = NewHub(new Claim(ClaimTypes.NameIdentifier, userId.ToString()));

        await hub.OnConnectedAsync();

        groups.Verify(g => g.AddToGroupAsync("conn-1", NotificationHub.UserGroup(userId), It.IsAny<CancellationToken>()), Times.Once);
        context.Verify(c => c.Abort(), Times.Never);
    }

    [Fact]
    public async Task Connect_WithoutUserId_IsAborted()
    {
        var (hub, groups, context) = NewHub();

        await hub.OnConnectedAsync();

        groups.Verify(g => g.AddToGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        context.Verify(c => c.Abort(), Times.Once);
    }

    [Fact]
    public async Task Publisher_SendsChangedEvent_ToRecipientGroups()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var proxy = new Mock<IClientProxy>();
        var clients = new Mock<IHubClients>();
        IReadOnlyList<string>? sentTo = null;
        clients.Setup(c => c.Groups(It.IsAny<IReadOnlyList<string>>()))
            .Callback<IReadOnlyList<string>>(g => sentTo = g)
            .Returns(proxy.Object);
        var hub = new Mock<IHubContext<NotificationHub>>();
        hub.SetupGet(h => h.Clients).Returns(clients.Object);

        await new NotificationSignalPublisher(hub.Object).NotifyAsync([a, b]);

        sentTo.Should().BeEquivalentTo(NotificationHub.UserGroup(a), NotificationHub.UserGroup(b));
        proxy.Verify(p => p.SendCoreAsync(NotificationHub.ChangedEvent, It.Is<object?[]>(args => args.Length == 0),
            It.IsAny<CancellationToken>()), Times.Once);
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

    private static (NotificationHub Hub, Mock<IGroupManager> Groups, Mock<HubCallerContext> Context) NewHub(params Claim[] claims)
    {
        var context = new Mock<HubCallerContext>();
        context.SetupGet(c => c.ConnectionId).Returns("conn-1");
        context.SetupGet(c => c.ConnectionAborted).Returns(CancellationToken.None);
        context.SetupGet(c => c.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(claims, "test")));

        var groups = new Mock<IGroupManager>();
        var hub = new NotificationHub { Context = context.Object, Groups = groups.Object };
        return (hub, groups, context);
    }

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

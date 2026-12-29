using Microsoft.AspNetCore.SignalR;
using PanelForge.API.Hubs;
using PanelForge.Application.Common.Interfaces.Services;

namespace PanelForge.API.Services;

public sealed class NotificationSignalPublisher(
    IHubContext<NotificationHub> hub, AuthorizedHubSubscriptions<NotificationHub> subscriptions) : INotificationSignal
{
    public async Task NotifyAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default)
    {
        // Dữ liệu đã lưu xong: hub chậm không được giữ request của người dùng.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var recipients = new List<string>();
        foreach (var userId in userIds.Distinct())
        {
            recipients.AddRange(await subscriptions.GetAuthorizedConnectionIdsAsync(
                NotificationHub.UserGroup(userId), null, timeout.Token));
        }

        if (recipients.Count > 0)
            await hub.Clients.Clients(recipients).SendAsync(NotificationHub.ChangedEvent, timeout.Token);
    }
}

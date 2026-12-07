using Microsoft.AspNetCore.SignalR;
using PanelForge.API.Hubs;
using PanelForge.Application.Common.Interfaces.Services;

namespace PanelForge.API.Services;

public sealed class NotificationSignalPublisher(
    IHubContext<NotificationHub> hub, AuthorizedHubSubscriptions<NotificationHub> subscriptions) : INotificationSignal
{
    public async Task NotifyAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default)
    {
        var recipients = new List<string>();
        foreach (var userId in userIds.Distinct())
        {
            recipients.AddRange(await subscriptions.GetAuthorizedConnectionIdsAsync(
                NotificationHub.UserGroup(userId), null, ct));
        }

        if (recipients.Count > 0)
            await hub.Clients.Clients(recipients).SendAsync(NotificationHub.ChangedEvent, ct);
    }
}

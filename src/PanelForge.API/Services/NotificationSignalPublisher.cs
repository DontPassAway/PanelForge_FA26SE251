using Microsoft.AspNetCore.SignalR;
using PanelForge.API.Hubs;
using PanelForge.Application.Common.Interfaces.Services;

namespace PanelForge.API.Services;

public sealed class NotificationSignalPublisher : INotificationSignal
{
    private readonly IHubContext<NotificationHub> _hub;

    public NotificationSignalPublisher(IHubContext<NotificationHub> hub) => _hub = hub;

    public Task NotifyAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default) =>
        userIds.Count == 0
            ? Task.CompletedTask
            : _hub.Clients.Groups(userIds.Select(NotificationHub.UserGroup).ToList()).SendAsync(NotificationHub.ChangedEvent, ct);
}

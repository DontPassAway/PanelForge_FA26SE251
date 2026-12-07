using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;

namespace PanelForge.API.Hubs;

public abstract class AuthorizedHub<THub>(AuthorizedHubSubscriptions<THub> subscriptions) : Hub where THub : Hub
{
    protected Guid CurrentUserId()
    {
        var claim = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? Context.User?.FindFirstValue("sub");
        return Guid.TryParse(claim, out var id) ? id : Guid.Empty;
    }

    protected void Subscribe(string group, Guid userId) => subscriptions.Add(group, Context, userId);

    protected void Unsubscribe(string group) => subscriptions.Remove(group, Context.ConnectionId);

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        subscriptions.RemoveConnection(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

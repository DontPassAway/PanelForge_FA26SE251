using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.SignalR;
using PanelForge.API.Authentication;
using PanelForge.Application.Common.Interfaces.Persistence;

namespace PanelForge.API.Hubs;

/// <summary>
/// SignalR groups do not reauthorize their members. Track current subscriptions and revalidate
/// the account, session and resource permission before selecting recipients for every send.
/// </summary>
public sealed class AuthorizedHubSubscriptions<THub>(IServiceScopeFactory scopeFactory) where THub : Hub
{
    private readonly object _sync = new();
    private readonly Dictionary<string, Dictionary<string, Subscription>> _groups = new();
    private readonly Dictionary<string, HashSet<string>> _connections = new();

    internal void Add(string group, HubCallerContext context, Guid userId)
    {
        var sessionId = Guid.TryParse(context.User?.FindFirstValue("session_id"), out var session)
            ? (Guid?)session : null;

        lock (_sync)
        {
            if (context.ConnectionAborted.IsCancellationRequested) return;

            if (!_groups.TryGetValue(group, out var subscriptions))
                _groups[group] = subscriptions = new();
            subscriptions[context.ConnectionId] = new(context, userId, sessionId);

            if (!_connections.TryGetValue(context.ConnectionId, out var memberships))
                _connections[context.ConnectionId] = memberships = new();
            memberships.Add(group);
        }
    }

    internal void Remove(string group, string connectionId)
    {
        lock (_sync)
        {
            RemoveFromGroup(group, connectionId);
            if (_connections.TryGetValue(connectionId, out var memberships))
            {
                memberships.Remove(group);
                if (memberships.Count == 0) _connections.Remove(connectionId);
            }
        }
    }

    internal void RemoveConnection(string connectionId)
    {
        lock (_sync)
        {
            if (!_connections.Remove(connectionId, out var memberships)) return;
            foreach (var group in memberships) RemoveFromGroup(group, connectionId);
        }
    }

    private void RemoveFromGroup(string group, string connectionId)
    {
        if (!_groups.TryGetValue(group, out var subscriptions)) return;
        subscriptions.Remove(connectionId);
        if (subscriptions.Count == 0) _groups.Remove(group);
    }

    public async Task<IReadOnlyList<string>> GetAuthorizedConnectionIdsAsync(
        string group, Func<Guid, IRequest<bool>>? checkPermission, CancellationToken ct)
    {
        Subscription[] candidates;
        lock (_sync)
        {
            if (!_groups.TryGetValue(group, out var subscriptions)) return [];
            candidates = subscriptions.Values.ToArray();
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IPanelForgeDbContext>();
        var sender = checkPermission is null ? null : scope.ServiceProvider.GetRequiredService<ISender>();
        var sessionResults = new Dictionary<(Guid, Guid?), bool>();
        var permissionResults = new Dictionary<Guid, bool>();
        var allowed = new List<Subscription>(candidates.Length);
        foreach (var candidate in candidates)
        {
            var context = candidate.Context;
            if (context.ConnectionAborted.IsCancellationRequested) continue;

            var session = (candidate.UserId, candidate.SessionId);
            if (!sessionResults.TryGetValue(session, out var sessionValid))
            {
                sessionValid = await AccessTokenGuard.IsValidAsync(
                    db, candidate.UserId, candidate.SessionId, DateTime.UtcNow, ct, recordActivity: false);
                sessionResults.Add(session, sessionValid);
            }

            var permitted = sessionValid;
            if (sessionValid && checkPermission is not null && !permissionResults.TryGetValue(candidate.UserId, out permitted))
            {
                permitted = await sender!.Send(checkPermission(candidate.UserId), ct);
                permissionResults.Add(candidate.UserId, permitted);
            }

            if (permitted)
            {
                allowed.Add(candidate);
            }
            else
            {
                RemoveConnection(context.ConnectionId);
                context.Abort();
            }
        }

        lock (_sync)
        {
            if (!_groups.TryGetValue(group, out var remaining)) return [];
            return allowed
                .Where(c => !c.Context.ConnectionAborted.IsCancellationRequested
                    && remaining.TryGetValue(c.Context.ConnectionId, out var subscription)
                    && ReferenceEquals(subscription, c))
                .Select(c => c.Context.ConnectionId)
                .ToArray();
        }
    }

    private sealed record Subscription(HubCallerContext Context, Guid UserId, Guid? SessionId);
}

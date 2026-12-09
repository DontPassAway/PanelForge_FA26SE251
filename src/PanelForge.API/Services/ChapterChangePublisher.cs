using Microsoft.AspNetCore.SignalR;
using PanelForge.API.Hubs;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Chapters.Queries.CanJoinChapterStream;

namespace PanelForge.API.Services;

public sealed class ChapterChangePublisher(
    IHubContext<ProductionHub> hub,
    AuthorizedHubSubscriptions<ProductionHub> subscriptions,
    IHttpContextAccessor httpContext,
    ILogger<ChapterChangePublisher> logger) : IChapterChangePublisher
{
    public async Task PublishAsync(IReadOnlyCollection<Guid> chapterIds)
    {
        // The database has already committed. Give realtime delivery its own bounded lifetime.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var kind = httpContext.HttpContext?.GetRouteValue("controller")?.ToString();
        foreach (var chapterId in chapterIds)
        {
            try
            {
                var connections = await subscriptions.GetAuthorizedConnectionIdsAsync(ProductionHub.ChapterGroup(chapterId),
                    userId => new CanJoinChapterStreamQuery(chapterId, userId), timeout.Token);
                if (connections.Count > 0)
                    await hub.Clients.Clients(connections).SendAsync("ChapterChanged", new { chapterId, kind }, timeout.Token);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not publish ChapterChanged for chapter {ChapterId}", chapterId);
            }
        }
    }
}

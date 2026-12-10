using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using PanelForge.API.Hubs;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.UnitTests.Common;

namespace PanelForge.UnitTests.API;

internal sealed class SignalRTestContext : IAsyncDisposable
{
    private readonly string _databaseName = Guid.NewGuid().ToString();
    private readonly ServiceProvider _provider;

    public SignalRTestContext()
    {
        var services = new ServiceCollection();
        services.AddScoped<IPanelForgeDbContext>(_ => InMemoryDb.Create(databaseName: _databaseName));
        services.AddSingleton(Sender.Object);
        services.AddSingleton(typeof(AuthorizedHubSubscriptions<>));
        _provider = services.BuildServiceProvider();
    }

    public Mock<ISender> Sender { get; } = new();
    public AuthorizedHubSubscriptions<THub> Subscriptions<THub>() where THub : Hub =>
        _provider.GetRequiredService<AuthorizedHubSubscriptions<THub>>();

    public PanelForge.Infrastructure.Persistence.PanelForgeDbContext OpenDatabase() =>
        InMemoryDb.Create(databaseName: _databaseName);

    public static Mock<HubCallerContext> Connection(
        string connectionId, Guid userId, Guid? sessionId = null)
    {
        var context = new Mock<HubCallerContext>();
        context.SetupGet(c => c.ConnectionId).Returns(connectionId);
        var claims = new List<Claim>();
        if (userId != Guid.Empty) claims.Add(new(ClaimTypes.NameIdentifier, userId.ToString()));
        if (sessionId is Guid session) claims.Add(new("session_id", session.ToString()));

        context.SetupGet(c => c.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(claims, "test")));
        return context;
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();
}

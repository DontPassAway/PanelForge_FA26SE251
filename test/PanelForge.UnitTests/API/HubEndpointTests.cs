using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PanelForge.API.Hubs;

namespace PanelForge.UnitTests.API;

[Collection(TimingSensitiveCollection.Name)]
public class HubEndpointTests
{
    [Fact]
    public async Task EveryHubClosesAnOpenAuthenticatedWebSocketAtTokenExpiry()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test")
            .AddScheme<AuthenticationSchemeOptions, ExpiringAuthentication>("test", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSignalR();
        builder.Services.AddSingleton(new Moq.Mock<MediatR.ISender>().Object);
        builder.Services.AddSingleton(typeof(AuthorizedHubSubscriptions<>));

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapPanelForgeHubs();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await app.StartAsync(timeout.Token);
        var host = new Uri(app.Urls.Single());

        await Task.WhenAll(
            AssertClosesAfterExpiryAsync(host, "ai-stream", timeout.Token),
            AssertClosesAfterExpiryAsync(host, "production", timeout.Token),
            AssertClosesAfterExpiryAsync(host, "notifications", timeout.Token));
    }

    private static async Task AssertClosesAfterExpiryAsync(Uri host, string hub, CancellationToken ct)
    {
        using var client = new ClientWebSocket();
        var address = new UriBuilder(host) { Scheme = "ws", Path = $"/api/hubs/{hub}" }.Uri;
        await client.ConnectAsync(address, ct);
        var handshake = new ArraySegment<byte>(Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}\u001e"));
        await client.SendAsync(handshake, WebSocketMessageType.Text, endOfMessage: true, ct);

        var buffer = new ArraySegment<byte>(new byte[1024]);
        var first = await client.ReceiveAsync(buffer, ct);
        first.MessageType.Should().Be(WebSocketMessageType.Text);
        Encoding.UTF8.GetString(buffer.Array!, 0, first.Count).Should().StartWith("{}");

        WebSocketReceiveResult received;
        do
        {
            received = await client.ReceiveAsync(buffer, ct);
        }
        while (received.MessageType != WebSocketMessageType.Close);

        await client.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, ct);
    }

    private sealed class ExpiringAuthentication(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var user = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], Scheme.Name));
            var properties = new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddSeconds(2) };
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(user, properties, Scheme.Name)));
        }
    }
}

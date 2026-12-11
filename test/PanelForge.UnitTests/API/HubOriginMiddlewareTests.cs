using FluentAssertions;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using PanelForge.API.Hubs;

namespace PanelForge.UnitTests.API;

public class HubOriginMiddlewareTests
{
    [Theory]
    [InlineData("POST", "/api/hubs/production/negotiate", "https://studio.example.test", StatusCodes.Status204NoContent)]
    [InlineData("GET", "/api/hubs/ai-stream", "https://studio.example.test", StatusCodes.Status204NoContent)]
    [InlineData("GET", "/api/hubs/notifications", "https://other.example.test", StatusCodes.Status403Forbidden)]
    [InlineData("POST", "/api/hubs/production/negotiate", "https://other.example.test", StatusCodes.Status403Forbidden)]
    [InlineData("GET", "/api/hubs/production", "null", StatusCodes.Status403Forbidden)]
    [InlineData("GET", "/api/hubs/production", "", StatusCodes.Status403Forbidden)]
    [InlineData("GET", "/api/hubs/production", null, StatusCodes.Status204NoContent)]
    [InlineData("GET", "/api/notifications", "https://other.example.test", StatusCodes.Status204NoContent)]
    public async Task HubRequestsWithAnOriginMustMatchTheFrontendPolicy(
        string method, string path, string? origin, int expectedStatus)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        if (origin is not null) context.Request.Headers[HeaderNames.Origin] = origin;

        var cors = new CorsOptions();
        cors.AddPolicy("AllowFrontend", p => p.WithOrigins("https://studio.example.test").AllowCredentials());
        var middleware = new HubOriginMiddleware(http =>
        {
            http.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context, new DefaultCorsPolicyProvider(Options.Create(cors)));

        context.Response.StatusCode.Should().Be(expectedStatus);
    }
}

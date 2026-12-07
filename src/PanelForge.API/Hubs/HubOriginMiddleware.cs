using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.Net.Http.Headers;

namespace PanelForge.API.Hubs;

/// <summary>Enforce the frontend origin policy on all hub transports, including WebSocket upgrades.</summary>
public sealed class HubOriginMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, ICorsPolicyProvider corsPolicies)
    {
        var request = context.Request;
        if (request.Path.StartsWithSegments("/api/hubs") && request.Headers.TryGetValue(HeaderNames.Origin, out var origin))
        {
            var policy = await corsPolicies.GetPolicyAsync(context, "AllowFrontend");
            if (origin.Count != 1 || string.IsNullOrWhiteSpace(origin[0]) || policy?.IsOriginAllowed(origin[0]!) != true)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
        }

        await next(context);
    }
}

namespace PanelForge.API.Hubs;

public static class HubEndpoints
{
    public static void MapPanelForgeHubs(this IEndpointRouteBuilder endpoints)
    {
        // pf_access uses Path=/api. Keep the same paths through the reverse proxy.
        endpoints.MapHub<AiStreamHub>("/api/hubs/ai-stream", options => options.CloseOnAuthenticationExpiration = true);
        endpoints.MapHub<ProductionHub>("/api/hubs/production", options => options.CloseOnAuthenticationExpiration = true);
        endpoints.MapHub<NotificationHub>("/api/hubs/notifications", options => options.CloseOnAuthenticationExpiration = true);
    }
}

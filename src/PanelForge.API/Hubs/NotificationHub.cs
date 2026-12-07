using Microsoft.AspNetCore.Authorization;

namespace PanelForge.API.Hubs;

/// <summary>
/// UC-14: báo realtime có thông báo mới, client tải lại qua GET /api/notifications.
/// Mỗi kết nối tự đăng ký nhóm của chính người đăng nhập.
/// </summary>
[Authorize]
public sealed class NotificationHub(AuthorizedHubSubscriptions<NotificationHub> subscriptions)
    : AuthorizedHub<NotificationHub>(subscriptions)
{
    public const string ChangedEvent = "NotificationsChanged";
    public static string UserGroup(Guid userId) => $"user_{userId:D}";

    public override Task OnConnectedAsync()
    {
        var userId = CurrentUserId();
        if (userId == Guid.Empty)
        {
            Context.Abort();
            return Task.CompletedTask;
        }

        Subscribe(UserGroup(userId), userId);
        return base.OnConnectedAsync();
    }
}

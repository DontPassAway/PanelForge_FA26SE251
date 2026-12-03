using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace PanelForge.API.Hubs;

/// <summary>
/// UC-14: báo realtime "có thông báo mới" (sự kiện <c>NotificationsChanged</c>, không kèm nội dung).
/// Client nhận tín hiệu thì gọi lại GET /api/notifications; polling vẫn chạy làm dự phòng.
/// Mỗi kết nối tự vào group của chính người đăng nhập, client không chọn được group của người khác.
/// </summary>
[Authorize]
public sealed class NotificationHub : Hub
{
    public const string ChangedEvent = "NotificationsChanged";

    public static string UserGroup(Guid userId) => $"user_{userId:D}";

    public override async Task OnConnectedAsync()
    {
        var claim = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? Context.User?.FindFirstValue("sub");
        if (!Guid.TryParse(claim, out var userId))
        {
            Context.Abort();
            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(userId));
        await base.OnConnectedAsync();
    }
}

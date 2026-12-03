namespace PanelForge.Application.Common.Interfaces.Services;

/// <summary>
/// Báo realtime (SignalR) cho người nhận rằng họ vừa có thông báo mới, sau khi dữ liệu đã commit (UC-14).
/// Chỉ là tín hiệu, không mang nội dung: client gọi lại GET /api/notifications như lúc polling, nên quyền xem
/// và DTO không đổi. Lỗi gửi không được làm hỏng request (dữ liệu đã lưu, polling của client vẫn bắt kịp).
/// </summary>
public interface INotificationSignal
{
    Task NotifyAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default);
}

namespace PanelForge.Application.Common.Interfaces.Services;

/// <summary>Nội dung một push; <see cref="Data"/> là cặp khóa–giá trị để app mở đúng đích.</summary>
public sealed record PushMessage(string Title, string Body, IReadOnlyDictionary<string, string> Data);

/// <summary>Kết quả gửi: token không còn hợp lệ (gỡ app, hết hạn) cần xóa khỏi danh sách thiết bị.</summary>
public sealed record PushSendResult(int SuccessCount, IReadOnlyList<string> InvalidTokens);

/// <summary>Gửi push tới thiết bị (FCM; iOS đi qua FCM → APNs). TASK-43.</summary>
public interface IPushSender
{
    /// <summary>False khi máy chủ chưa cấu hình Firebase: thông báo vẫn nằm trong app, chỉ không gửi push.</summary>
    bool IsEnabled { get; }

    Task<PushSendResult> SendAsync(IReadOnlyList<string> tokens, PushMessage message, CancellationToken ct);
}

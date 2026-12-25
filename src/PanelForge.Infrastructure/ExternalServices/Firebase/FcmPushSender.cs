using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Microsoft.Extensions.Configuration;
using PanelForge.Application.Common.Interfaces.Services;

namespace PanelForge.Infrastructure.ExternalServices.Firebase;

/// <summary>
/// Gửi push qua Firebase Cloud Messaging (Android trực tiếp, iOS qua APNs đã gắn trong dự án Firebase). TASK-43.
/// Dùng chung FirebaseApp với đăng nhập Google (<c>Firebase:ProjectId</c>, <c>Firebase:ServiceAccountKeyPath</c>);
/// chưa cấu hình Firebase hoặc <c>Push:Enabled=false</c> thì tắt, thông báo vẫn có trong app.
/// </summary>
public sealed class FcmPushSender : IPushSender
{
    private const int MaxTokensPerCall = 500; // giới hạn của FCM multicast

    private readonly bool _enabledByConfig;

    public FcmPushSender(IConfiguration configuration) =>
        _enabledByConfig = configuration.GetValue("Push:Enabled", true);

    public bool IsEnabled => _enabledByConfig && FirebaseApp.DefaultInstance is not null;

    public async Task<PushSendResult> SendAsync(IReadOnlyList<string> tokens, PushMessage message, CancellationToken ct)
    {
        if (!IsEnabled || tokens.Count == 0) return new PushSendResult(0, []);

        var messaging = FirebaseMessaging.DefaultInstance;
        var success = 0;
        var invalid = new List<string>();
        foreach (var chunk in tokens.Chunk(MaxTokensPerCall))
        {
            var response = await messaging.SendEachForMulticastAsync(new MulticastMessage
            {
                Tokens = chunk,
                Notification = new Notification { Title = message.Title, Body = message.Body },
                Data = message.Data,
                Android = new AndroidConfig { Priority = Priority.High },
                Apns = new ApnsConfig { Aps = new Aps { Sound = "default" } },
            }, ct);

            success += response.SuccessCount;
            for (var i = 0; i < response.Responses.Count; i++)
            {
                var code = response.Responses[i].Exception?.MessagingErrorCode;
                // Chỉ lỗi chắc chắn do token (InvalidArgument còn có thể do nội dung, không xóa máy vì nó).
                if (code is MessagingErrorCode.Unregistered or MessagingErrorCode.SenderIdMismatch)
                    invalid.Add(chunk[i]);
            }
        }
        return new PushSendResult(success, invalid);
    }
}

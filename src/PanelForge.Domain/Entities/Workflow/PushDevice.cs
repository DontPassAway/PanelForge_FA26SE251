using PanelForge.Domain.Common;

namespace PanelForge.Domain.Entities.Workflow;

/// <summary>Token push (FCM; iOS đi qua FCM tới APNs) của một thiết bị đã đăng nhập (TASK-43).</summary>
public class PushDevice : BaseEntity
{
    public const int MaxTokenLength = 512;
    public const int MaxDevicesPerUser = 10;

    public Guid UserId { get; private set; }
    public string Token { get; private set; } = default!;

    /// <summary>android | ios | web.</summary>
    public string Platform { get; private set; } = default!;

    public DateTime LastSeenAt { get; private set; }

    private PushDevice() { }

    public static PushDevice Create(Guid userId, string token, string platform)
    {
        var device = new PushDevice { UserId = userId };
        device.Assign(userId, token, platform);
        return device;
    }

    /// <summary>Một token chỉ thuộc một người: máy đổi tài khoản thì token chuyển sang tài khoản mới.</summary>
    public void Assign(Guid userId, string token, string platform)
    {
        if (userId == Guid.Empty) throw new ArgumentException("Thiếu người dùng.", nameof(userId));
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        if (token.Length > MaxTokenLength) throw new ArgumentException("Token quá dài.", nameof(token));
        var p = platform?.Trim().ToLowerInvariant();
        if (p is not ("android" or "ios" or "web")) throw new ArgumentException("Nền tảng phải là android, ios hoặc web.", nameof(platform));

        UserId = userId;
        Token = token.Trim();
        Platform = p;
        LastSeenAt = DateTime.UtcNow;
        UpdatedAt = LastSeenAt;
    }
}

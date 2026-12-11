using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Identity;

namespace PanelForge.Application.Features.Auth.Common;

public enum LoginMethod { Password, TrustedDevice, TwoFactor, RecoveryCode, ExternalProvider, EmailVerification }

public enum LoginFailureReason { InvalidCredentials, EmailNotConfirmed, InvalidTwoFactorCode }

/// <summary>Dữ liệu có cấu trúc của một sự kiện bảo mật, lưu ở <see cref="AuditLog.ChangesJson"/>. Không chứa mật khẩu, OTP hay token.</summary>
public sealed record SecurityEventData(
    LoginMethod? Method = null,
    LoginFailureReason? Reason = null,
    string? DeviceType = null,
    string? Browser = null,
    string? OperatingSystem = null);

/// <summary>
/// Sự kiện bảo mật của tài khoản ghi vào AuditLog sẵn có (BR-18), là nguồn của lịch sử đăng nhập và hoạt động bảo mật.
/// UserId của bản ghi là chủ tài khoản; riêng sự kiện do người khác làm (<see cref="ByOthers"/>) thì UserId là người làm
/// và EntityId là chủ tài khoản.
/// </summary>
internal static class SecurityAudit
{
    public const string Login = "LOGIN";
    public const string LoginFailed = "LOGIN_FAILED";
    public const string TwoFactorFailed = "LOGIN_2FA_FAILED";
    public const string Logout = "LOGOUT";
    public const string PasswordChanged = "CHANGE_PASSWORD";
    public const string PasswordReset = "RESET_PASSWORD";
    public const string TwoFactorEnabled = "ENABLE_2FA";
    public const string TwoFactorDisabled = "DISABLE_2FA";
    public const string RecoveryCodesRegenerated = "REGENERATE_RECOVERY_CODES";
    public const string SessionRevoked = "REVOKE_SESSION";
    public const string OtherSessionsRevoked = "REVOKE_OTHER_SESSIONS";
    public const string AllSessionsRevoked = "REVOKE_ALL_SESSIONS";
    /// <summary>Hệ thống tự thu hồi: đổi / đặt lại mật khẩu, refresh token bị dùng lại.</summary>
    public const string SessionsRevoked = "SESSIONS_REVOKED";

    public const string PasswordResetByAdmin = "ADMIN_RESET_PASSWORD";
    public const string SessionRevokedByStudio = "STUDIO_REVOKE_SESSION";

    public static readonly string[] ByOthers = [PasswordResetByAdmin, SessionRevokedByStudio];

    /// <summary>AuditLog không xoá được (BR-18) nên mỗi tài khoản chỉ ghi tối đa chừng này lần sai mật khẩu mỗi giờ.</summary>
    public const int MaxLoginFailuresPerHour = 20;

    /// <summary>Quá số lần sai mật khẩu này trong <see cref="PasswordLockoutWindow"/> thì tạm khoá đăng nhập theo tài khoản.</summary>
    public const int MaxPasswordFailures = 10;
    public static readonly TimeSpan PasswordLockoutWindow = TimeSpan.FromMinutes(15);

    /// <summary>Quá số lần sai mã 2FA này trong <see cref="TwoFactorWindow"/> thì từ chối mọi mã: chặn dò mã từ nhiều IP.</summary>
    public const int MaxTwoFactorFailures = 10;
    public static readonly TimeSpan TwoFactorWindow = TimeSpan.FromMinutes(15);

    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Sự kiện do chính chủ tài khoản thực hiện (hoặc nhắm vào tài khoản khi chưa đăng nhập).</summary>
    public static AuditLog Event(
        string action, User user, string details, string? ipAddress = null, string? userAgent = null,
        LoginMethod? method = null, LoginFailureReason? reason = null, Guid? sessionId = null)
    {
        var device = DeviceDetector.Parse(userAgent);
        return AuditLog.Create(
            action: action,
            entityName: sessionId is null ? "User" : "Session",
            entityId: (sessionId ?? user.Id).ToString(),
            userId: user.Id,
            userEmail: user.Email,
            changesJson: JsonSerializer.Serialize(
                new SecurityEventData(method, reason, device.DeviceType, device.Browser, device.OperatingSystem), Json),
            ipAddress: ipAddress,
            details: details);
    }

    /// <summary>Ghi một lần sai mật khẩu, có giới hạn theo giờ. Chỉ thêm vào context, chưa lưu.</summary>
    public static async Task AddLoginFailureAsync(
        IPanelForgeDbContext db, User user, LoginFailureReason reason, string? ipAddress, string? userAgent, CancellationToken ct)
    {
        if (await CountSinceAsync(db, user.Id, LoginFailed, TimeSpan.FromHours(1), ct) >= MaxLoginFailuresPerHour) return;
        db.AuditLogs.Add(Event(LoginFailed, user, "Đăng nhập thất bại.", ipAddress, userAgent, LoginMethod.Password, reason));
    }

    public static async Task<bool> IsLoginBlockedAsync(IPanelForgeDbContext db, Guid userId, CancellationToken ct)
        => await CountSinceAsync(db, userId, LoginFailed, PasswordLockoutWindow, ct) >= MaxPasswordFailures;

    public static async Task<bool> IsTwoFactorBlockedAsync(IPanelForgeDbContext db, Guid userId, CancellationToken ct)
        => await CountSinceAsync(db, userId, TwoFactorFailed, TwoFactorWindow, ct) >= MaxTwoFactorFailures;

    private static Task<int> CountSinceAsync(IPanelForgeDbContext db, Guid userId, string action, TimeSpan window, CancellationToken ct)
    {
        var since = DateTime.UtcNow - window;
        return db.AuditLogs.CountAsync(a => a.UserId == userId && a.Action == action && a.TimestampUtc >= since, ct);
    }

    /// <summary>Null với bản ghi cũ không có dữ liệu cấu trúc.</summary>
    public static SecurityEventData ReadData(string? json)
    {
        try
        {
            return string.IsNullOrEmpty(json) ? new() : JsonSerializer.Deserialize<SecurityEventData>(json, Json) ?? new();
        }
        catch (JsonException)
        {
            return new();
        }
    }
}

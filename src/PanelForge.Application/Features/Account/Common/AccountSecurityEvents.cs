using System.Linq.Expressions;
using PanelForge.Application.Features.Auth.Common;
using PanelForge.Domain.Entities.Audit;

namespace PanelForge.Application.Features.Account.Common;

/// <summary>Loại hoạt động bảo mật trả cho client (client tự dịch nhãn).</summary>
public enum AccountSecurityEventType
{
    LoginSucceeded,
    LoginFailed,
    LoggedOut,
    PasswordChanged,
    PasswordReset,
    PasswordResetByAdmin,
    TwoFactorEnabled,
    TwoFactorDisabled,
    RecoveryCodesRegenerated,
    SessionRevoked,
    SessionRevokedByStudio,
    OtherSessionsRevoked,
    AllSessionsRevoked,
    /// <summary>Hệ thống tự đăng xuất các phiên: đổi / đặt lại mật khẩu, hoặc phát hiện token bị dùng lại.</summary>
    SessionsRevokedBySystem,
    ProfileUpdated
}

/// <summary>Lọc và đổi AuditLog thành hoạt động bảo mật của đúng một tài khoản.</summary>
internal static class AccountSecurityEvents
{
    private const string ProfileUpdate = "UPDATE_USER";

    private static readonly Dictionary<string, AccountSecurityEventType> Types = new()
    {
        [SecurityAudit.Login] = AccountSecurityEventType.LoginSucceeded,
        [SecurityAudit.LoginFailed] = AccountSecurityEventType.LoginFailed,
        [SecurityAudit.TwoFactorFailed] = AccountSecurityEventType.LoginFailed,
        [SecurityAudit.Logout] = AccountSecurityEventType.LoggedOut,
        [SecurityAudit.PasswordChanged] = AccountSecurityEventType.PasswordChanged,
        [SecurityAudit.PasswordReset] = AccountSecurityEventType.PasswordReset,
        [SecurityAudit.PasswordResetByAdmin] = AccountSecurityEventType.PasswordResetByAdmin,
        [SecurityAudit.TwoFactorEnabled] = AccountSecurityEventType.TwoFactorEnabled,
        [SecurityAudit.TwoFactorDisabled] = AccountSecurityEventType.TwoFactorDisabled,
        [SecurityAudit.RecoveryCodesRegenerated] = AccountSecurityEventType.RecoveryCodesRegenerated,
        [SecurityAudit.SessionRevoked] = AccountSecurityEventType.SessionRevoked,
        [SecurityAudit.SessionRevokedByStudio] = AccountSecurityEventType.SessionRevokedByStudio,
        [SecurityAudit.OtherSessionsRevoked] = AccountSecurityEventType.OtherSessionsRevoked,
        [SecurityAudit.AllSessionsRevoked] = AccountSecurityEventType.AllSessionsRevoked,
        [SecurityAudit.SessionsRevoked] = AccountSecurityEventType.SessionsRevokedBySystem,
        [ProfileUpdate] = AccountSecurityEventType.ProfileUpdated
    };

    private static readonly string[] OwnActions =
        Types.Keys.Except(SecurityAudit.ByOthers).Except([ProfileUpdate]).ToArray();

    public static AccountSecurityEventType TypeOf(string action) => Types[action];

    /// <summary>
    /// WorkspaceId null ở nhánh đầu: Producer thu hồi phiên của thành viên cũng ghi REVOKE_SESSION dưới tên Producer, đó không
    /// phải hoạt động trên tài khoản của Producer. Sửa hồ sơ lấy từ audit tự động của bảng users, chỉ khi đổi cột hồ sơ.
    /// </summary>
    public static Expression<Func<AuditLog, bool>> OfAccount(Guid userId)
    {
        var entityId = userId.ToString();
        var byOthers = SecurityAudit.ByOthers;
        var own = OwnActions;
        return a =>
            (a.UserId == userId && a.WorkspaceId == null && own.Contains(a.Action))
            || (a.EntityName == "User" && a.EntityId == entityId && byOthers.Contains(a.Action))
            || (a.EntityName == "User" && a.EntityId == entityId && a.UserId == userId && a.Action == ProfileUpdate
                && a.ChangesJson != null
                && (a.ChangesJson.Contains("\"FullName\"") || a.ChangesJson.Contains("\"PhoneNumber\"")
                    || a.ChangesJson.Contains("\"AvatarUrl\"") || a.ChangesJson.Contains("\"ProfileCoverPresetId\"")));
    }
}

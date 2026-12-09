using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiConfig.Common;

/// <summary>
/// Plan 24 quy tắc 8: API chính của một tuyến bị từ chối key (401/403) thì báo mọi Admin,
/// tối đa một lần mỗi giờ mỗi API. Dòng audit vừa là vết, vừa là mốc chống báo lặp.
/// Chỉ thêm vào context; người gọi lưu cùng lần ghi bước hoặc usage.
/// </summary>
public static class AiAlerts
{
    public const string AuthFailedCode = "PROVIDER_AUTH_FAILED";
    public const string AuditAction = "AI_PRIMARY_KEY_REJECTED";
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);

    /// <summary>Lượt này có cho thấy API chính bị từ chối key không.</summary>
    public static bool PrimaryRejected(string? errorCode, bool answeredByFallback, bool primaryAuthFailed) =>
        primaryAuthFailed || (!answeredByFallback && errorCode == AuthFailedCode);

    public static async Task PrimaryRejectedAsync(IPanelForgeDbContext db, AiCapability capability, CancellationToken ct)
    {
        var primary = await db.AiRoutes.AsNoTracking()
            .Where(r => r.Capability == capability)
            .Join(db.AiProviderCredentials, r => r.PrimaryCredentialId, c => c.Id, (r, c) => new { c.Id, c.Name })
            .FirstOrDefaultAsync(ct);
        if (primary is null) return;

        var key = primary.Id.ToString();
        var since = DateTime.UtcNow - Window;
        if (await db.AuditLogs.AsNoTracking().AnyAsync(a => a.Action == AuditAction && a.EntityId == key && a.TimestampUtc >= since, ct))
            return;

        var route = AiRoutes.Describe([new(capability, false)]);
        db.AuditLogs.Add(AuditLog.Create(AuditAction, nameof(AiProviderCredential), key,
            details: $"Tuyến {route}: API \"{primary.Name}\" bị nhà cung cấp từ chối key (401/403)."));

        var adminIds = await db.Users.AsNoTracking()
            .Where(u => u.Role == SystemRole.Admin && u.IsActive)
            .Select(u => u.Id)
            .ToListAsync(ct);
        foreach (var adminId in adminIds)
            db.Notifications.Add(Notification.Create(adminId, NotificationType.AiPrimaryKeyRejected,
                "API AI chính bị từ chối key",
                $"Tuyến {route} đang dùng API \"{primary.Name}\" nhưng nhà cung cấp từ chối key (401/403). " +
                "Lượt gọi đã chuyển sang API dự phòng nếu có. Kiểm tra key trong Cấu hình AI."));
    }
}

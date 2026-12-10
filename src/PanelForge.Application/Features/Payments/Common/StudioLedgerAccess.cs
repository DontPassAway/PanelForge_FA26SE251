using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Payments.Common;

/// <summary>
/// Ai xem được sổ giao dịch mở khoá chương của một Studio: Owner/Producer hoặc Publisher đang hoạt động của Studio đó.
/// Chỉ xem: mọi tiền vào tài khoản nền tảng do Admin cấu hình (Q13), Studio không cấu hình tài khoản nhận tiền.
/// </summary>
public static class StudioLedgerAccess
{
    public static async Task<bool> CanViewAsync(IPanelForgeDbContext db, Guid workspaceId, Guid userId, CancellationToken ct) =>
        await EditionWorkGuard.IsProducerAsync(db, workspaceId, userId, ct)
        || await db.WorkspaceMembers.AsNoTracking().AnyAsync(m => m.WorkspaceId == workspaceId && m.UserId == userId
            && m.Role == WorkspaceRole.Publisher && m.Status == WorkspaceMemberStatus.Active, ct);
}

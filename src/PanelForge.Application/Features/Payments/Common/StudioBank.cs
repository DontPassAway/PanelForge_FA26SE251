using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Payments.Common;

/// <summary>
/// Q52: tài khoản ngân hàng riêng của Studio nhận tiền mở khoá chương bằng VietQR, tách khỏi tài khoản nền tảng của Admin.
/// Producer/Owner cấu hình và đối soát; Publisher của Studio chỉ xem.
/// </summary>
public static class StudioBank
{
    public static Task<PlatformBank.Account?> CurrentAsync(IPanelForgeDbContext db, Guid workspaceId, CancellationToken ct) =>
        db.StudioBankAccounts
            .AsNoTracking()
            .Where(a => a.WorkspaceId == workspaceId && !a.IsDeleted)
            .OrderByDescending(a => a.CreatedAt)
            .Select(a => new PlatformBank.Account(a.BankBin, a.BankName, a.AccountNo, a.AccountName))
            .FirstOrDefaultAsync(ct);

    /// <summary>Owner hoặc Producer đang hoạt động của Studio. Admin nền tảng không thay Studio nhận tiền.</summary>
    public static Task<bool> CanManageAsync(IPanelForgeDbContext db, Guid workspaceId, Guid userId, CancellationToken ct) =>
        EditionWorkGuard.IsProducerAsync(db, workspaceId, userId, ct);

    public static async Task<bool> CanViewAsync(IPanelForgeDbContext db, Guid workspaceId, Guid userId, CancellationToken ct) =>
        await CanManageAsync(db, workspaceId, userId, ct)
        || await db.WorkspaceMembers.AsNoTracking().AnyAsync(m => m.WorkspaceId == workspaceId && m.UserId == userId
            && m.Role == WorkspaceRole.Publisher && m.Status == WorkspaceMemberStatus.Active, ct);

    public static async Task<string?> ReviewDeniedReasonAsync(
        IPanelForgeDbContext db, PaymentTransaction tx, Guid userId, bool callerIsAdmin, CancellationToken ct)
    {
        if (callerIsAdmin)
            return tx.Type is PaymentTransactionType.StudioPackage or PaymentTransactionType.StudioResources
                ? null : "Admin chỉ đối soát gói Studio và gói tài nguyên.";

        if (tx.Type == PaymentTransactionType.ChapterUnlock && tx.PaidToStudio && tx.WorkspaceId is { } workspaceId
            && await CanManageAsync(db, workspaceId, userId, ct))
            return null;
        return "Chỉ Producer hoặc chủ Studio được đối soát đơn mở khóa chuyển vào tài khoản Studio.";
    }
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Payments.Common;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Application.Features.StudioPlans.Common;
using PanelForge.Application.Features.StudioPlans.Models;
using PanelForge.Application.Features.StudioResources.Common;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.StudioPlans.Commands.PurchaseStudioPlan;

/// <summary>
/// POST /api/wallet/studio-plans/{id}/purchase — mua một gói Studio bằng số dư Ví (D13).
/// Lần mua đầu cấp <c>CanCreateStudio</c> vĩnh viễn (BR-22); mọi lần mua cộng tài nguyên của gói vào kho Producer (D12).
/// Trừ đúng giá hiện hành của gói, không tin giá client; giá client thấy khác → 409 PRICE_CHANGED.
/// Giao dịch là doanh thu nền tảng nên không gắn Workspace/Series.
/// OPS-43: gói mua thêm (<see cref="StudioPlanKind.TopUp"/>) chỉ cho người đã có quyền tạo Studio và không cấp quyền.
/// Gói mở Studio 0đ (Miễn phí) chỉ nhận khi chưa có quyền, nên mỗi tài khoản nhận một lần; không trừ Ví,
/// không tạo giao dịch (giao dịch 0đ không hợp lệ), lượt nhận ghi audit với EntityId là id gói.
/// Gói mở Studio nâng giới hạn số Studio của kho lên số của gói (lấy gói cao nhất, không cộng dồn).
/// </summary>
public sealed record PurchaseStudioPlanCommand(Guid UserId, Guid PlanId, int ExpectedPriceVnd)
    : IRequest<Result<PurchaseStudioPlanResponse>>;

public sealed class PurchaseStudioPlanCommandHandler
    : IRequestHandler<PurchaseStudioPlanCommand, Result<PurchaseStudioPlanResponse>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly DefaultBankSettings _defaultBank;

    public PurchaseStudioPlanCommandHandler(IPanelForgeDbContext db, DefaultBankSettings defaultBank)
    {
        _db = db;
        _defaultBank = defaultBank;
    }

    public async Task<Result<PurchaseStudioPlanResponse>> Handle(PurchaseStudioPlanCommand command, CancellationToken ct)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == command.UserId, ct);
        if (user is null || !user.IsActive)
            return Failure("Người dùng không tồn tại hoặc đã bị vô hiệu hóa.", ResultErrorCodes.Unauthorized);

        // BR-07: Admin không giữ Studio.
        if (user.Role != SystemRole.User)
            return Failure("Tài khoản Admin không mua được gói Studio.", ResultErrorCodes.Forbidden);

        var plan = await _db.StudioPlans.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == command.PlanId && p.IsActive && !p.IsDeleted, ct);
        if (plan is null)
            return Failure("Gói Studio không tồn tại hoặc đã ngừng bán.", ResultErrorCodes.NotFound);

        if (command.ExpectedPriceVnd != plan.PriceVnd)
            return Failure(
                $"Giá gói đã thay đổi (kỳ vọng {command.ExpectedPriceVnd:N0}đ, hiện tại {plan.PriceVnd:N0}đ). Vui lòng tải lại.",
                ResultErrorCodes.PriceChanged);

        if (plan.Kind == StudioPlanKind.TopUp && !user.CanCreateStudio)
            return Failure("Gói mua thêm dành cho người đã mở Studio. Hãy chọn một gói mở Studio trước.",
                ResultErrorCodes.Forbidden);

        if (plan.IsFree)
            return await ClaimFreePlanAsync(user, plan, ct);

        var wallet = await _db.ReaderWallets.FirstOrDefaultAsync(w => w.UserId == user.Id && !w.IsDeleted, ct);
        var balance = (int)(wallet?.BalanceVnd ?? 0m);
        if (wallet is null || balance < plan.PriceVnd)
            return Failure(
                $"Số dư trong Ví không đủ để mua gói (thiếu {plan.PriceVnd - balance:N0}đ). Vui lòng nạp thêm.",
                ResultErrorCodes.Validation);

        wallet.DeductBalance(plan.PriceVnd);

        var orderCode = await OrderCodeGenerator.GenerateUniqueAsync(_db, ct);
        var bank = await PlatformBank.CurrentAsync(_db, _defaultBank, ct);
        var transaction = PaymentTransaction.Create(
            userId: user.Id,
            orderCode: orderCode,
            type: PaymentTransactionType.StudioPackage,
            amountVnd: plan.PriceVnd,
            qrImageUrl: "",
            bankBin: bank.Bin,
            bankAccountNo: bank.AccountNo,
            bankAccountName: bank.AccountName,
            studioPlanId: plan.Id);
        transaction.Approve(user.Id, DateTime.UtcNow);
        _db.PaymentTransactions.Add(transaction);

        var openedStudio = plan.Kind == StudioPlanKind.OpenStudio && !user.CanCreateStudio;
        if (openedStudio) user.GrantStudioCreation();
        var pool = await StudioResourceLedger.EnsurePoolAsync(_db, user.Id, ct);
        pool.Add(plan.StorageBytes, plan.AiTokens);
        if (plan.MaxStudios is { } maxStudios) pool.ApplyPlanStudioLimit(maxStudios, openedStudio);

        _db.AuditLogs.Add(AuditLog.Create(
            action: StudioPlanAudit.Purchased,
            entityName: nameof(PaymentTransaction),
            entityId: transaction.Id.ToString(),
            userId: user.Id,
            details: $"Mua gói Studio \"{plan.Name}\" ({plan.Id}) {plan.PriceVnd:N0}đ bằng Ví ({transaction.OrderCode}): " +
                     $"+{plan.StorageBytes:N0} byte lưu trữ, +{plan.AiTokens:N0} token AI" +
                     (openedStudio ? ", cấp quyền tạo Studio." : ".")));

        // Ví dùng updated_at làm concurrency token: hai lần mua cùng lúc → lần sau nhận 409, không trừ trùng.
        await _db.SaveChangesAsync(ct);

        return Result<PurchaseStudioPlanResponse>.Success(new PurchaseStudioPlanResponse(
            PlanId: plan.Id,
            PlanName: plan.Name,
            PriceVnd: plan.PriceVnd,
            StorageBytesAdded: plan.StorageBytes,
            AiTokensAdded: plan.AiTokens,
            RemainingBalanceVnd: (int)wallet.BalanceVnd,
            OrderCode: transaction.OrderCode,
            OpenedStudio: openedStudio,
            CanCreateStudio: true,
            MaxStudios: pool.MaxStudios));
    }

    private async Task<Result<PurchaseStudioPlanResponse>> ClaimFreePlanAsync(
        Domain.Entities.Identity.User user, StudioPlan plan, CancellationToken ct)
    {
        if (user.CanCreateStudio)
            return Failure("Gói Miễn phí chỉ dùng để mở Studio đầu tiên. Tài khoản của bạn đã có quyền tạo Studio.",
                ResultErrorCodes.AlreadyOwned);

        // Mỗi tài khoản nhận một lần: đã có kho (từng nhận/mua gói) nghĩa là quyền đã bị Admin thu hồi,
        // nhận lại gói Miễn phí sẽ vừa vượt quyết định thu hồi vừa cộng thêm tài nguyên miễn phí.
        var claimedBefore = await _db.StudioResourcePools.AnyAsync(p => p.OwnerId == user.Id, ct)
            || await _db.AuditLogs.AnyAsync(a => a.UserId == user.Id && a.Action == StudioPlanAudit.FreePlanClaimed, ct);
        if (claimedBefore)
            return Failure("Gói Miễn phí chỉ nhận một lần cho mỗi tài khoản. Liên hệ Admin nếu cần mở lại quyền tạo Studio.",
                ResultErrorCodes.AlreadyOwned);

        user.GrantStudioCreation();
        var pool = await StudioResourceLedger.EnsurePoolAsync(_db, user.Id, ct);
        pool.Add(plan.StorageBytes, plan.AiTokens);
        if (plan.MaxStudios is { } maxStudios) pool.ApplyPlanStudioLimit(maxStudios, opensStudio: true);

        _db.AuditLogs.Add(AuditLog.Create(
            action: StudioPlanAudit.FreePlanClaimed,
            entityName: nameof(StudioPlan),
            entityId: plan.Id.ToString(),
            userId: user.Id,
            details: $"Nhận gói Studio Miễn phí \"{plan.Name}\" ({plan.Id}): " +
                     $"+{plan.StorageBytes:N0} byte lưu trữ, +{plan.AiTokens:N0} token AI, cấp quyền tạo Studio."));

        // Hai lần nhận cùng lúc: kho mới vướng unique owner_id, kho có sẵn vướng xmin → lần sau lỗi, không cộng kho hai lần.
        await _db.SaveChangesAsync(ct);

        var wallet = await _db.ReaderWallets.AsNoTracking().FirstOrDefaultAsync(w => w.UserId == user.Id && !w.IsDeleted, ct);
        return Result<PurchaseStudioPlanResponse>.Success(new PurchaseStudioPlanResponse(
            PlanId: plan.Id,
            PlanName: plan.Name,
            PriceVnd: 0,
            StorageBytesAdded: plan.StorageBytes,
            AiTokensAdded: plan.AiTokens,
            RemainingBalanceVnd: (int)(wallet?.BalanceVnd ?? 0m),
            OrderCode: "",
            OpenedStudio: true,
            CanCreateStudio: true,
            MaxStudios: pool.MaxStudios));
    }

    private static Result<PurchaseStudioPlanResponse> Failure(string message, string code) =>
        Result<PurchaseStudioPlanResponse>.Failure(message, code);
}

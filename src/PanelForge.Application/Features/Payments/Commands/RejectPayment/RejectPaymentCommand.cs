using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Payments.Common;
using PanelForge.Domain.Enums;
using PanelForge.Application.Features.Notifications.Reader;

namespace PanelForge.Application.Features.Payments.Commands.RejectPayment;

public sealed record RejectPaymentCommand(
    Guid? WorkspaceId,
    Guid TransactionId,
    Guid ProducerUserId,
    string? Reason = null
) : IRequest<Result<string>>;

public sealed class RejectPaymentCommandHandler : IRequestHandler<RejectPaymentCommand, Result<string>>
{
    private readonly IPanelForgeDbContext _db;

    public RejectPaymentCommandHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<string>> Handle(RejectPaymentCommand command, CancellationToken ct)
    {
        var tx = await _db.PaymentTransactions
            .FirstOrDefaultAsync(t => t.Id == command.TransactionId && (command.WorkspaceId == null || t.WorkspaceId == command.WorkspaceId) && !t.IsDeleted, ct);

        if (tx == null)
            return Result<string>.Failure("Không tìm thấy giao dịch thanh toán trong Workspace này.", ResultErrorCodes.NotFound);

        // Q13: đơn VietQR tự xác nhận qua SePay; Admin chỉ đối soát tay gói Studio và gói tài nguyên.
        if (tx.Type is not (PaymentTransactionType.StudioPackage or PaymentTransactionType.StudioResources))
            return Result<string>.Failure("Admin chỉ đối soát gói Studio và gói tài nguyên.", ResultErrorCodes.Forbidden);

        if (tx.Status != PaymentTransactionStatus.Pending)
            return Result<string>.Failure($"Giao dịch đã ở trạng thái {tx.Status}, không thể từ chối.", ResultErrorCodes.Validation);

        tx.Reject(command.ProducerUserId, command.Reason);
        if (ReaderNotifications.ForWallet(tx) is { } notice) _db.Notifications.Add(notice); // TASK-43 (đơn nạp Ví)
        await _db.SaveChangesAsync(ct);

        return Result<string>.Success($"Đã từ chối giao dịch {tx.OrderCode}.");
    }
}

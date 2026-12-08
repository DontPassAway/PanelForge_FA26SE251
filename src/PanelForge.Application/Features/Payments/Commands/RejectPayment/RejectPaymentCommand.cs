using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Payments.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Payments.Commands.RejectPayment;

public sealed record RejectPaymentCommand(
    Guid? WorkspaceId,
    Guid TransactionId,
    Guid ProducerUserId,
    string? Reason = null,
    bool CallerIsAdmin = true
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

        if (tx.Status != PaymentTransactionStatus.Pending)
            return Result<string>.Failure($"Giao dịch đã ở trạng thái {tx.Status}, không thể từ chối.", ResultErrorCodes.Validation);

        // Q52: người đối soát là người thấy sao kê của tài khoản nhận tiền.
        var denied = await StudioBank.ReviewDeniedReasonAsync(_db, tx, command.ProducerUserId, command.CallerIsAdmin, ct);
        if (denied is not null)
            return Result<string>.Failure(denied, ResultErrorCodes.Forbidden);

        tx.Reject(command.ProducerUserId, command.Reason);
        await _db.SaveChangesAsync(ct);

        return Result<string>.Success($"Đã từ chối giao dịch {tx.OrderCode}.");
    }
}

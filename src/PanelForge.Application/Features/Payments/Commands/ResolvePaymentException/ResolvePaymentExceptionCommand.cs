using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Audit;
using PanelForge.Domain.Entities.Payments;

namespace PanelForge.Application.Features.Payments.Commands.ResolvePaymentException;

public sealed record ResolvePaymentExceptionRequest(string? Note = null);

public sealed record ResolvePaymentExceptionCommand(Guid ExceptionId, Guid AdminUserId, string? Note = null)
    : IRequest<Result<string>>;

public sealed class ResolvePaymentExceptionCommandHandler(IPanelForgeDbContext db)
    : IRequestHandler<ResolvePaymentExceptionCommand, Result<string>>
{
    public async Task<Result<string>> Handle(ResolvePaymentExceptionCommand cmd, CancellationToken ct)
    {
        var ex = await db.PaymentExceptions.FirstOrDefaultAsync(e => e.Id == cmd.ExceptionId, ct);
        if (ex is null)
            return Result<string>.Failure("Không tìm thấy ngoại lệ tiền vào.", ResultErrorCodes.NotFound);

        if (ex.Status == PaymentExceptionStatus.Resolved)
            return Result<string>.Failure("Ngoại lệ này đã được xử lý trước đó.", ResultErrorCodes.Conflict);

        ex.Resolve(cmd.AdminUserId, cmd.Note);
        db.AuditLogs.Add(AuditLog.Create(
            action: "RESOLVE_PAYMENT_EXCEPTION",
            entityName: "PaymentException",
            entityId: ex.Id.ToString(),
            userId: cmd.AdminUserId,
            details: $"Đánh dấu đã xử lý ngoại lệ {ex.OrderCode} ({ex.Reason}): {cmd.Note ?? "không ghi chú"}"));

        await db.SaveChangesAsync(ct);
        return Result<string>.Success("Đã đánh dấu ngoại lệ đã xử lý.");
    }
}

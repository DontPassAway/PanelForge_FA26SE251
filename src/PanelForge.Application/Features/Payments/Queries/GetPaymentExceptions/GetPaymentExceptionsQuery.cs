using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Payments;

namespace PanelForge.Application.Features.Payments.Queries.GetPaymentExceptions;

public sealed record PaymentExceptionDto(
    Guid Id,
    string OrderCode,
    Guid? UserId,
    string? UserName,
    string? UserEmail,
    decimal AmountVnd,
    string Reason,
    string ProviderReference,
    string? BankReferenceCode,
    string? BankAccountNo,
    string? Details,
    string Status,
    DateTime CreatedAt,
    DateTime? ResolvedAt,
    string? ResolutionNote,
    string? RefundOrderCode);

public sealed record GetPaymentExceptionsQuery(string? Status = null)
    : IRequest<Result<IReadOnlyList<PaymentExceptionDto>>>;

public sealed class GetPaymentExceptionsQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetPaymentExceptionsQuery, Result<IReadOnlyList<PaymentExceptionDto>>>
{
    public async Task<Result<IReadOnlyList<PaymentExceptionDto>>> Handle(GetPaymentExceptionsQuery q, CancellationToken ct)
    {
        var query = db.PaymentExceptions.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(q.Status) && !q.Status.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            if (!Enum.TryParse<PaymentExceptionStatus>(q.Status.Trim(), true, out var status))
                return Result<IReadOnlyList<PaymentExceptionDto>>.Failure("Trạng thái không hợp lệ.", ResultErrorCodes.Validation);
            query = query.Where(e => e.Status == status);
        }

        var items = await (from ex in query
                           join u in db.Users.AsNoTracking() on ex.UserId equals (Guid?)u.Id into users
                           from u in users.DefaultIfEmpty()
                           orderby ex.Status ascending, ex.CreatedAt descending
                           select new PaymentExceptionDto(
                               ex.Id,
                               ex.OrderCode,
                               ex.UserId,
                               u != null ? u.FullName : null,
                               u != null ? u.Email : null,
                               ex.AmountVnd,
                               ex.Reason.ToString(),
                               ex.ProviderReference,
                               ex.BankReferenceCode,
                               ex.BankAccountNo,
                               ex.Details,
                               ex.Status.ToString(),
                               ex.CreatedAt,
                               ex.ResolvedAt,
                               ex.ResolutionNote,
                               ex.RefundOrderCode))
            .Take(200)
            .ToListAsync(ct);

        return Result<IReadOnlyList<PaymentExceptionDto>>.Success(items);
    }
}

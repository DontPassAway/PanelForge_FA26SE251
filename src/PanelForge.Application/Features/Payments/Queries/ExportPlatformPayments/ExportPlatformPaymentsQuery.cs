using System.Text;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Payments.Queries.ExportPlatformPayments;

public sealed record ExportPlatformPaymentsResult(byte[] Content, string FileName);

public sealed record ExportPlatformPaymentsQuery(
    string? Type = null,
    string? Status = null,
    string? Search = null,
    DateTime? From = null,
    DateTime? To = null) : IRequest<Result<ExportPlatformPaymentsResult>>;

public sealed class ExportPlatformPaymentsQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<ExportPlatformPaymentsQuery, Result<ExportPlatformPaymentsResult>>
{
    public async Task<Result<ExportPlatformPaymentsResult>> Handle(ExportPlatformPaymentsQuery q, CancellationToken ct)
    {
        var query = db.PaymentTransactions.AsNoTracking().Where(t => !t.IsDeleted);

        if (!string.IsNullOrWhiteSpace(q.Type) && !q.Type.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            if (!Enum.TryParse<PaymentTransactionType>(q.Type.Trim(), true, out var parsedType) || !Enum.IsDefined(parsedType))
                return Result<ExportPlatformPaymentsResult>.Failure("Loại giao dịch không hợp lệ.", ResultErrorCodes.Validation);
            query = query.Where(t => t.Type == parsedType);
        }

        if (!string.IsNullOrWhiteSpace(q.Status) && !q.Status.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            if (Enum.TryParse<PaymentTransactionStatus>(q.Status.Trim(), true, out var parsedStatus))
                query = query.Where(t => t.Status == parsedStatus);
        }

        if (q.From is { } start) query = query.Where(t => (t.ConfirmedAt ?? t.CreatedAt) >= start);
        if (q.To is { } to) query = query.Where(t => (t.ConfirmedAt ?? t.CreatedAt) < to);

        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var search = q.Search.Trim().ToLower();
            query = query.Where(t =>
                t.OrderCode.ToLower().Contains(search) ||
                t.User.FullName.ToLower().Contains(search) ||
                t.User.Email.ToLower().Contains(search));
        }

        var rows = await query
            .OrderByDescending(t => t.CreatedAt)
            .Take(10_000)
            .Select(t => new
            {
                t.OrderCode,
                UserName = t.User.FullName,
                UserEmail = t.User.Email,
                Type = t.Type.ToString(),
                t.AmountVnd,
                Status = t.Status.ToString(),
                t.CreatedAt,
                t.ConfirmedAt
            })
            .ToListAsync(ct);

        var sb = new StringBuilder();
        sb.AppendLine("OrderCode,UserName,UserEmail,Type,AmountVnd,Status,CreatedAtUtc,ConfirmedAtUtc");
        foreach (var r in rows)
        {
            sb.AppendLine(string.Join(",",
                Csv(r.OrderCode),
                Csv(r.UserName),
                Csv(r.UserEmail),
                Csv(r.Type),
                r.AmountVnd.ToString("0"),
                Csv(r.Status),
                Csv(r.CreatedAt.ToString("O")),
                Csv(r.ConfirmedAt?.ToString("O") ?? "")));
        }

        var bom = Encoding.UTF8.GetPreamble();
        var bytes = bom.Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return Result<ExportPlatformPaymentsResult>.Success(
            new ExportPlatformPaymentsResult(bytes, $"platform-payments-{DateTime.UtcNow:yyyyMMdd}.csv"));
    }

    private static string Csv(string value)
    {
        // Guard against spreadsheet formula injection on exported cells.
        var safe = value.StartsWith('=') || value.StartsWith('+') || value.StartsWith('-') || value.StartsWith('@')
            ? "'" + value
            : value;
        return $"\"{safe.Replace("\"", "\"\"")}\"";
    }
}

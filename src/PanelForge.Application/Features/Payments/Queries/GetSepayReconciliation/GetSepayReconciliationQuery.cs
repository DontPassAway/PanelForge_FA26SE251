using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Payments.Queries.GetSepayReconciliation;

public sealed record SepayDiscrepancyDto(
    string Source,
    string OrderCode,
    string? BankReferenceCode,
    decimal AmountVnd,
    Guid? UserId,
    string Note);

public sealed record SepayReconciliationDayDto(
    Guid Id,
    DateOnly Date,
    decimal SystemTotalVnd,
    decimal SepayTotalVnd,
    decimal DifferenceVnd,
    string Status,
    string? ErrorMessage,
    DateTime CheckedAtUtc,
    IReadOnlyList<SepayDiscrepancyDto> Discrepancies);

public sealed record GetSepayReconciliationQuery(DateOnly? From = null, DateOnly? To = null)
    : IRequest<Result<IReadOnlyList<SepayReconciliationDayDto>>>;

public sealed class GetSepayReconciliationQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetSepayReconciliationQuery, Result<IReadOnlyList<SepayReconciliationDayDto>>>
{
    public async Task<Result<IReadOnlyList<SepayReconciliationDayDto>>> Handle(
        GetSepayReconciliationQuery q, CancellationToken ct)
    {
        var query = db.SepayReconciliationDays.AsNoTracking();
        if (q.From is { } from) query = query.Where(d => d.Date >= from);
        if (q.To is { } to) query = query.Where(d => d.Date <= to);

        var rows = await query
            .OrderByDescending(d => d.Date)
            .Take(90)
            .ToListAsync(ct);

        var dtos = rows.Select(d => new SepayReconciliationDayDto(
            d.Id,
            d.Date,
            d.SystemTotalVnd,
            d.SepayTotalVnd,
            d.DifferenceVnd,
            d.Status.ToString(),
            d.ErrorMessage,
            d.CheckedAtUtc,
            JsonSerializer.Deserialize<List<SepayDiscrepancyDto>>(d.DiscrepanciesJson) ?? []))
            .ToList();

        return Result<IReadOnlyList<SepayReconciliationDayDto>>.Success(dtos);
    }
}

public sealed record SepayExternalTx(string ReferenceCode, string OrderCode, decimal AmountVnd);

public interface ISepayTransactionsClient
{
    Task<Result<IReadOnlyList<SepayExternalTx>>> FetchIncomingAsync(DateOnly date, CancellationToken ct);
}

public sealed record RunSepayReconciliationCommand(DateOnly? Date = null)
    : IRequest<Result<SepayReconciliationDayDto>>;

public sealed class RunSepayReconciliationCommandHandler(
    IPanelForgeDbContext db,
    ISepayTransactionsClient? sepayClient = null)
    : IRequestHandler<RunSepayReconciliationCommand, Result<SepayReconciliationDayDto>>
{
    public async Task<Result<SepayReconciliationDayDto>> Handle(RunSepayReconciliationCommand cmd, CancellationToken ct)
    {
        var targetDate = cmd.Date ?? DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));
        var start = targetDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var end = start.AddDays(1);

        var systemTxs = await db.PaymentTransactions.AsNoTracking()
            .Where(t => !t.IsDeleted
                && t.Type == PaymentTransactionType.Topup
                && t.Status == PaymentTransactionStatus.Approved
                && (t.ConfirmedAt ?? t.CreatedAt) >= start
                && (t.ConfirmedAt ?? t.CreatedAt) < end)
            .Select(t => new { t.OrderCode, t.ProviderReference, t.AmountVnd, t.UserId })
            .ToListAsync(ct);

        var systemTotal = systemTxs.Sum(t => t.AmountVnd);
        var existing = await db.SepayReconciliationDays.FirstOrDefaultAsync(d => d.Date == targetDate, ct);

        if (sepayClient is null)
        {
            var err = "Chưa cấu hình kết nối API SePay để lấy sao kê.";
            var day = Upsert(existing, targetDate, systemTotal, 0m, SepayReconciliationStatus.FetchError, [], err);
            await db.SaveChangesAsync(ct);
            return Result<SepayReconciliationDayDto>.Success(ToDto(day, []));
        }

        var sepayRes = await sepayClient.FetchIncomingAsync(targetDate, ct);
        if (!sepayRes.IsSuccess)
        {
            var day = Upsert(existing, targetDate, systemTotal, 0m, SepayReconciliationStatus.FetchError, [], sepayRes.ErrorMessage);
            await db.SaveChangesAsync(ct);
            return Result<SepayReconciliationDayDto>.Success(ToDto(day, []));
        }

        var sepayTxs = sepayRes.Value!;
        var sepayTotal = sepayTxs.Sum(s => s.AmountVnd);
        var discrepancies = new List<SepayDiscrepancyDto>();

        var sysRefs = systemTxs.Select(s => s.ProviderReference).Where(r => !string.IsNullOrEmpty(r)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sepayRefs = sepayTxs.Select(s => s.ReferenceCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var s in sepayTxs.Where(s => !sysRefs.Contains(s.ReferenceCode) && !sysRefs.Contains($"sepay:{s.ReferenceCode}")))
        {
            discrepancies.Add(new SepayDiscrepancyDto("SePayOnly", s.OrderCode, s.ReferenceCode, s.AmountVnd, null, "Có ở SePay nhưng chưa cộng vào Ví."));
        }
        foreach (var t in systemTxs.Where(t => string.IsNullOrEmpty(t.ProviderReference)
            || (!sepayRefs.Contains(t.ProviderReference) && !sepayRefs.Contains(t.ProviderReference.Replace("sepay:", "", StringComparison.OrdinalIgnoreCase)))))
        {
            discrepancies.Add(new SepayDiscrepancyDto("SystemOnly", t.OrderCode, t.ProviderReference, t.AmountVnd, t.UserId, "Có trong hệ thống nhưng không thấy ở SePay."));
        }

        var status = discrepancies.Count == 0 && systemTotal == sepayTotal
            ? SepayReconciliationStatus.Matched
            : SepayReconciliationStatus.Mismatch;

        var saved = Upsert(existing, targetDate, systemTotal, sepayTotal, status, discrepancies, null);
        await db.SaveChangesAsync(ct);
        return Result<SepayReconciliationDayDto>.Success(ToDto(saved, discrepancies));
    }

    private SepayReconciliationDay Upsert(
        SepayReconciliationDay? existing,
        DateOnly date,
        decimal systemTotal,
        decimal sepayTotal,
        SepayReconciliationStatus status,
        List<SepayDiscrepancyDto> discrepancies,
        string? error)
    {
        var json = JsonSerializer.Serialize(discrepancies);
        if (existing is null)
        {
            var created = SepayReconciliationDay.Create(date, systemTotal, sepayTotal, status, json, error);
            db.SepayReconciliationDays.Add(created);
            return created;
        }
        existing.UpdateResult(systemTotal, sepayTotal, status, json, error);
        return existing;
    }

    private static SepayReconciliationDayDto ToDto(SepayReconciliationDay d, IReadOnlyList<SepayDiscrepancyDto> discrepancies) =>
        new(d.Id, d.Date, d.SystemTotalVnd, d.SepayTotalVnd, d.DifferenceVnd, d.Status.ToString(), d.ErrorMessage, d.CheckedAtUtc, discrepancies);
}

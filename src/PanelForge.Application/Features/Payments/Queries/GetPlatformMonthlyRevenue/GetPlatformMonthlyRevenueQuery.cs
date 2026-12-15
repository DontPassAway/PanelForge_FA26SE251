using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Payments.Queries.GetPlatformMonthlyRevenue;

public sealed record GetPlatformMonthlyRevenueQuery(int Months = 12)
    : IRequest<Result<IReadOnlyList<PlatformMonthlyRevenueDto>>>;

public sealed class GetPlatformMonthlyRevenueQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetPlatformMonthlyRevenueQuery, Result<IReadOnlyList<PlatformMonthlyRevenueDto>>>
{
    public async Task<Result<IReadOnlyList<PlatformMonthlyRevenueDto>>> Handle(
        GetPlatformMonthlyRevenueQuery query,
        CancellationToken ct)
    {
        var months = Math.Clamp(query.Months, 1, 24);
        var now = DateTime.UtcNow;
        var currentMonthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var start = currentMonthStart.AddMonths(-(months - 1));

        var rows = await db.PaymentTransactions
            .AsNoTracking()
            .Where(t => !t.IsDeleted
                && t.Status == PaymentTransactionStatus.Approved
                && (t.ConfirmedAt ?? t.CreatedAt) >= start
                && (t.ConfirmedAt ?? t.CreatedAt) <= now)
            .Select(t => new
            {
                At = t.ConfirmedAt ?? t.CreatedAt,
                t.Type,
                t.AmountVnd
            })
            .ToListAsync(ct);

        var result = new List<PlatformMonthlyRevenueDto>(months);
        for (int i = 0; i < months; i++)
        {
            var mStart = start.AddMonths(i);
            var mEnd = mStart.AddMonths(1);
            var inMonth = rows.Where(r => r.At >= mStart && r.At < mEnd).ToList();

            var topups = inMonth.Where(r => r.Type == PaymentTransactionType.Topup).Sum(r => r.AmountVnd);
            var packages = inMonth.Where(r => r.Type == PaymentTransactionType.StudioPackage || r.Type == PaymentTransactionType.StudioResources).Sum(r => r.AmountVnd);
            var unlocks = inMonth.Where(r => r.Type == PaymentTransactionType.ChapterUnlock).Sum(r => r.AmountVnd);

            result.Add(new PlatformMonthlyRevenueDto(
                Month: mStart.ToString("yyyy-MM"),
                TopupsVnd: topups,
                PackagesVnd: packages,
                UnlocksVnd: unlocks,
                IsCurrentMonth: mStart == currentMonthStart));
        }

        return Result<IReadOnlyList<PlatformMonthlyRevenueDto>>.Success(result);
    }
}

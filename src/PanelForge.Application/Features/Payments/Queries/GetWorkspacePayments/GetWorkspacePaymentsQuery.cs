using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Models;
using PanelForge.Application.Features.Payments.Common;
using PanelForge.Application.Features.Payments.Models;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Payments.Queries.GetWorkspacePayments;

/// <summary>
/// Studio chỉ xem đơn mở khóa. WorkspaceId null dành cho gói Studio và tài nguyên.
/// <c>ViewerUserId</c> có giá trị khi người xem không phải Admin: phải là Producer/Owner hoặc Publisher của Studio.
/// </summary>
public sealed record GetWorkspacePaymentsQuery(
    Guid? WorkspaceId,
    string? Status = null,
    Guid? SeriesId = null,
    string? Search = null,
    int PageIndex = 1,
    int PageSize = 20,
    Guid? ViewerUserId = null,
    string? PackageType = null,
    DateTime? From = null,
    DateTime? To = null
) : IRequest<Result<WorkspacePaymentsResponseDto>>;

public sealed class GetWorkspacePaymentsQueryHandler : IRequestHandler<GetWorkspacePaymentsQuery, Result<WorkspacePaymentsResponseDto>>
{
    private readonly IPanelForgeDbContext _db;

    public GetWorkspacePaymentsQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<WorkspacePaymentsResponseDto>> Handle(GetWorkspacePaymentsQuery q, CancellationToken ct)
    {
        if (q.ViewerUserId is { } viewerId
            && (q.WorkspaceId is not { } viewWorkspaceId || !await StudioLedgerAccess.CanViewAsync(_db, viewWorkspaceId, viewerId, ct)))
            return Result<WorkspacePaymentsResponseDto>.Failure(
                "Chỉ Producer hoặc Publisher của Studio xem được giao dịch của Studio.", ResultErrorCodes.Forbidden);

        var pageIndex = Math.Max(1, q.PageIndex);
        var pageSize = Math.Clamp(q.PageSize, 1, 100);

        var scoped = _db.PaymentTransactions.Where(t => !t.IsDeleted);
        if (q.WorkspaceId is { } studioId)
        {
            scoped = scoped.Where(t => t.WorkspaceId == studioId && t.Type == PaymentTransactionType.ChapterUnlock);
        }

        List<PackageSalesBucket>? sales = null;
        List<PlatformDailyBucketDto>? dailySeries = null;
        if (q.WorkspaceId is null)
        {
            if (q.From.HasValue && q.To.HasValue && q.From >= q.To)
                return Result<WorkspacePaymentsResponseDto>.Failure("Khoảng ngày không hợp lệ.");
            var typeFilter = !string.IsNullOrWhiteSpace(q.PackageType) ? q.PackageType.Trim() : null;
            if (!string.IsNullOrEmpty(typeFilter) && !typeFilter.Equals("All", StringComparison.OrdinalIgnoreCase))
            {
                if (!Enum.TryParse<PaymentTransactionType>(typeFilter, true, out var parsedType) || !Enum.IsDefined(parsedType))
                    return Result<WorkspacePaymentsResponseDto>.Failure("Loại giao dịch không hợp lệ.");
                scoped = scoped.Where(t => t.Type == parsedType);
            }
            if (q.From is { } start) scoped = scoped.Where(t => (t.ConfirmedAt ?? t.CreatedAt) >= start);
            if (q.To is { } to) scoped = scoped.Where(t => (t.ConfirmedAt ?? t.CreatedAt) < to);
            if (q.From.HasValue && q.To.HasValue && (q.To.Value - q.From.Value).TotalDays <= 366)
            {
                var buckets = await (from tx in scoped
                    join plan in _db.StudioPlans on tx.StudioPlanId equals (Guid?)plan.Id into plans
                    from plan in plans.DefaultIfEmpty()
                    group tx by new { Day = (tx.ConfirmedAt ?? tx.CreatedAt).Date, tx.Type, tx.Status, Plan = plan == null ? null : plan.Name } into g
                    orderby g.Key.Day
                    select new { g.Key.Day, g.Key.Type, g.Key.Status, g.Key.Plan, Orders = g.Count(), Amount = g.Sum(t => t.AmountVnd) }).ToListAsync(ct);
                sales = buckets.Select(b => new PackageSalesBucket(DateOnly.FromDateTime(b.Day), b.Type.ToString(),
                    b.Status.ToString(), b.Plan, b.Orders, b.Status == PaymentTransactionStatus.Approved ? b.Amount : 0m)).ToList();

                dailySeries = buckets
                    .Where(b => b.Status == PaymentTransactionStatus.Approved)
                    .GroupBy(b => DateOnly.FromDateTime(b.Day))
                    .OrderBy(g => g.Key)
                    .Select(g => new PlatformDailyBucketDto(
                        g.Key,
                        g.Where(x => x.Type == PaymentTransactionType.Topup).Sum(x => x.Amount),
                        g.Where(x => x.Type == PaymentTransactionType.StudioPackage || x.Type == PaymentTransactionType.StudioResources).Sum(x => x.Amount),
                        g.Where(x => x.Type == PaymentTransactionType.ChapterUnlock).Sum(x => x.Amount)))
                    .ToList();
            }
        }

        var approvedQuery = scoped.Where(t => t.Status == PaymentTransactionStatus.Approved);
        var revenue = await approvedQuery.SumAsync(t => (decimal?)t.AmountVnd, ct) ?? 0m;
        var totalTopupsVnd = q.WorkspaceId is null
            ? await approvedQuery.Where(t => t.Type == PaymentTransactionType.Topup).SumAsync(t => (decimal?)t.AmountVnd, ct) ?? 0m
            : 0m;
        var totalPackagesVnd = q.WorkspaceId is null
            ? await approvedQuery.Where(t => t.Type == PaymentTransactionType.StudioPackage || t.Type == PaymentTransactionType.StudioResources).SumAsync(t => (decimal?)t.AmountVnd, ct) ?? 0m
            : 0m;
        var totalUnlocksVnd = q.WorkspaceId is null
            ? await approvedQuery.Where(t => t.Type == PaymentTransactionType.ChapterUnlock).SumAsync(t => (decimal?)t.AmountVnd, ct) ?? 0m
            : revenue;
        var pendingCount = await scoped.CountAsync(t => t.Status == PaymentTransactionStatus.Pending, ct);

        var byLanguage = (await scoped
                .Where(t => t.Status == PaymentTransactionStatus.Approved && t.Type == PaymentTransactionType.ChapterUnlock)
                .GroupBy(t => t.Language)
                .Select(g => new { Language = g.Key, Amount = g.Sum(t => t.AmountVnd), Count = g.Count() })
                .ToListAsync(ct))
            .GroupBy(r => ContentLanguages.Normalize(r.Language) ?? ContentLanguages.Original)
            .Select(g => new PaymentLanguageRevenueDto(g.Key, g.Sum(r => r.Amount), g.Sum(r => r.Count)))
            .OrderByDescending(r => r.RevenueVnd)
            .ToList();

        var totalUnlocked = q.WorkspaceId == null ? 0 : await _db.ChapterEntitlements
            .CountAsync(e => !e.IsDeleted && e.WorkspaceId == q.WorkspaceId, ct);

        var paidTxCount = await scoped.CountAsync(t => t.Status == PaymentTransactionStatus.Approved, ct);

        var summary = new WorkspacePaymentsSummaryDto(
            TotalRevenueVnd: q.WorkspaceId is null ? totalTopupsVnd + totalPackagesVnd : revenue,
            PendingCount: pendingCount,
            TotalUnlockedChapters: totalUnlocked,
            PaidTransactionsCount: paidTxCount,
            TotalTopupsVnd: totalTopupsVnd,
            TotalUnlockRevenueVnd: totalUnlocksVnd,
            ByLanguage: byLanguage,
            PackageSales: sales,
            TotalPackagesVnd: totalPackagesVnd,
            DailySeries: dailySeries
        );

        // 2. Query danh sách giao dịch
        var query = scoped.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(q.Status) && !q.Status.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            if (Enum.TryParse<PaymentTransactionStatus>(q.Status, true, out var parsedStatus))
            {
                query = query.Where(t => t.Status == parsedStatus);
            }
        }

        if (q.SeriesId.HasValue)
        {
            query = query.Where(t => t.SeriesId == q.SeriesId.Value);
        }

        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var search = q.Search.Trim().ToLower();
            query = query.Where(t =>
                t.OrderCode.ToLower().Contains(search) ||
                t.User.FullName.ToLower().Contains(search) ||
                t.User.Email.ToLower().Contains(search));
        }

        var totalItems = await query.CountAsync(ct);

        var items = await query
            .OrderByDescending(t => t.CreatedAt)
            .ThenByDescending(t => t.Id)
            .Skip(PaginationGuard.SafeSkip(pageIndex, pageSize))
            .Take(pageSize)
            .Select(t => new WorkspacePaymentItemDto(
                t.Id,
                t.OrderCode,
                t.User.FullName,
                t.User.Email,
                t.User.AvatarUrl,
                t.Type.ToString(),
                t.SeriesId,
                t.Series != null ? t.Series.Title : null,
                t.ChapterId,
                t.Chapter != null ? (decimal?)t.Chapter.ChapterNumber : null,
                t.Chapter != null ? t.Chapter.Title : null,
                t.AmountVnd,
                t.Status.ToString(),
                t.QrImageUrl,
                t.CreatedAt,
                t.ConfirmedAt,
                t.ConfirmedByUser != null ? t.ConfirmedByUser.FullName
                    : t.Status == PaymentTransactionStatus.Approved ? "SePay (tự động)" : null,
                t.RejectionReason
            ))
            .ToListAsync(ct);

        var pagedResult = new PagedResult<WorkspacePaymentItemDto>(
            items,
            totalItems,
            pageIndex,
            pageSize,
            (int)Math.Ceiling(totalItems / (double)pageSize)
        );

        return Result<WorkspacePaymentsResponseDto>.Success(new WorkspacePaymentsResponseDto(summary, pagedResult));
    }
}


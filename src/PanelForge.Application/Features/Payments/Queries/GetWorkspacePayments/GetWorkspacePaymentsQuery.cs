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
/// Giao dịch VietQR/Ví của một Studio; <c>WorkspaceId = null</c> là toàn nền tảng (gồm đơn nạp Ví không thuộc Studio, Q13).
/// <c>ViewerUserId</c> có giá trị khi người xem không phải Admin: phải là Producer/Owner hoặc Publisher của Studio (Q52).
/// </summary>
public sealed record GetWorkspacePaymentsQuery(
    Guid? WorkspaceId,
    string? Status = null,
    Guid? SeriesId = null,
    string? Search = null,
    int PageIndex = 1,
    int PageSize = 20,
    Guid? ViewerUserId = null
) : IRequest<Result<WorkspacePaymentsResponseDto>>;

public sealed class GetWorkspacePaymentsQueryHandler : IRequestHandler<GetWorkspacePaymentsQuery, Result<WorkspacePaymentsResponseDto>>
{
    private readonly IPanelForgeDbContext _db;

    public GetWorkspacePaymentsQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<WorkspacePaymentsResponseDto>> Handle(GetWorkspacePaymentsQuery q, CancellationToken ct)
    {
        if (q.ViewerUserId is { } viewerId
            && (q.WorkspaceId is not { } viewWorkspaceId || !await StudioBank.CanViewAsync(_db, viewWorkspaceId, viewerId, ct)))
            return Result<WorkspacePaymentsResponseDto>.Failure(
                "Chỉ Producer hoặc Publisher của Studio xem được giao dịch của Studio.", ResultErrorCodes.Forbidden);

        var pageIndex = Math.Max(1, q.PageIndex);
        var pageSize = Math.Clamp(q.PageSize, 1, 100);

        // 1. KPI Summary (Q13 / BR-32 / AUD-BE-07): tách tiền nạp ví (Topup) khỏi doanh thu mở khóa (ChapterUnlock).
        var scoped = _db.PaymentTransactions
            .Where(t => !t.IsDeleted && (q.WorkspaceId == null || t.WorkspaceId == q.WorkspaceId));

        var totalUnlockRevenue = await scoped
            .Where(t => t.Status == PaymentTransactionStatus.Approved && t.Type == PaymentTransactionType.ChapterUnlock)
            .SumAsync(t => (decimal?)t.AmountVnd, ct) ?? 0m;

        var totalTopups = await scoped
            .Where(t => t.Status == PaymentTransactionStatus.Approved && t.Type == PaymentTransactionType.Topup)
            .SumAsync(t => (decimal?)t.AmountVnd, ct) ?? 0m;

        var pendingCount = await scoped.CountAsync(t => t.Status == PaymentTransactionStatus.Pending, ct);

        var studioAccountRevenue = await scoped
            .Where(t => t.Status == PaymentTransactionStatus.Approved && t.Type == PaymentTransactionType.ChapterUnlock && t.PaidToStudio)
            .SumAsync(t => (decimal?)t.AmountVnd, ct) ?? 0m;

        var pendingStudioCount = await scoped.CountAsync(t => t.Status == PaymentTransactionStatus.Pending && t.PaidToStudio, ct);

        var byLanguage = (await scoped
                .Where(t => t.Status == PaymentTransactionStatus.Approved && t.Type == PaymentTransactionType.ChapterUnlock)
                .GroupBy(t => t.Language)
                .Select(g => new { Language = g.Key, Amount = g.Sum(t => t.AmountVnd), Count = g.Count() })
                .ToListAsync(ct))
            .GroupBy(r => ContentLanguages.Normalize(r.Language) ?? ContentLanguages.Original)
            .Select(g => new PaymentLanguageRevenueDto(g.Key, g.Sum(r => r.Amount), g.Sum(r => r.Count)))
            .OrderByDescending(r => r.RevenueVnd)
            .ToList();

        var totalUnlocked = await _db.ChapterEntitlements
            .CountAsync(e => !e.IsDeleted && (q.WorkspaceId == null || e.WorkspaceId == q.WorkspaceId), ct);

        var paidTxCount = await scoped.CountAsync(t => t.Status == PaymentTransactionStatus.Approved, ct);

        var summary = new WorkspacePaymentsSummaryDto(
            TotalRevenueVnd: totalUnlockRevenue,
            PendingCount: pendingCount,
            TotalUnlockedChapters: totalUnlocked,
            PaidTransactionsCount: paidTxCount,
            TotalTopupsVnd: totalTopups,
            TotalUnlockRevenueVnd: totalUnlockRevenue,
            StudioAccountRevenueVnd: studioAccountRevenue,
            PendingStudioCount: pendingStudioCount,
            ByLanguage: byLanguage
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
            .Skip((pageIndex - 1) * pageSize)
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
                t.RejectionReason,
                t.PaidToStudio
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


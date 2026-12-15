using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Admin.Models;
using PanelForge.Application.Features.StudioPlans.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Admin.Queries.GetAdminUsers;

/// <summary>GET /api/admin/users — danh sách tài khoản, mới nhất trước (UC-01).</summary>
public sealed record GetAdminUsersQuery(int Page = 1, int PageSize = 20)
    : IRequest<Result<AdminUserListResponse>>;

public sealed class GetAdminUsersQueryHandler
    : IRequestHandler<GetAdminUsersQuery, Result<AdminUserListResponse>>
{
    private readonly IPanelForgeDbContext _dbContext;

    public GetAdminUsersQueryHandler(IPanelForgeDbContext dbContext) => _dbContext = dbContext;

    public async Task<Result<AdminUserListResponse>> Handle(
        GetAdminUsersQuery query,
        CancellationToken cancellationToken)
    {
        var page = query.Page < 1 ? 1 : query.Page;
        var pageSize = query.PageSize is < 1 or > 100 ? 20 : query.PageSize;

        var total = await _dbContext.Users.CountAsync(cancellationToken);
        var users = await _dbContext.Users
            .AsNoTracking()
            .OrderByDescending(u => u.CreatedAt)
            .Skip(PaginationGuard.SafeSkip(page, pageSize))
            .Take(pageSize)
            .Select(u => new
            {
                u.Id,
                u.Email,
                u.FullName,
                u.PhoneNumber,
                u.Role,
                u.CanCreateStudio,
                u.IsActive,
                u.IsEmailConfirmed,
                u.TwoFactorEnabled,
                u.CreatedAt,
            })
            .ToListAsync(cancellationToken);

        var userIds = users.Select(u => u.Id).ToList();
        var planByUser = await ResolveCurrentPlansAsync(userIds, cancellationToken);

        var items = users.Select(u => new AdminUserListItemDto(
            u.Id,
            u.Email,
            u.FullName,
            u.PhoneNumber,
            u.Role.ToString(),
            u.CanCreateStudio,
            u.IsActive,
            u.IsEmailConfirmed,
            u.TwoFactorEnabled,
            u.CreatedAt,
            planByUser.GetValueOrDefault(u.Id))).ToList();

        return Result<AdminUserListResponse>.Success(new AdminUserListResponse(total, page, pageSize, items));
    }

    private async Task<Dictionary<Guid, string>> ResolveCurrentPlansAsync(
        List<Guid> userIds,
        CancellationToken ct)
    {
        var result = new Dictionary<Guid, string>();
        if (userIds.Count == 0) return result;

        var paidPurchases = await (
            from tx in _dbContext.PaymentTransactions.AsNoTracking()
            join plan in _dbContext.StudioPlans.AsNoTracking() on tx.StudioPlanId equals (Guid?)plan.Id
            where userIds.Contains(tx.UserId)
                  && !tx.IsDeleted
                  && tx.Type == PaymentTransactionType.StudioPackage
                  && tx.Status == PaymentTransactionStatus.Approved
            orderby tx.CreatedAt descending
            select new { tx.UserId, PlanName = plan.Name })
            .ToListAsync(ct);

        foreach (var row in paidPurchases)
            result.TryAdd(row.UserId, row.PlanName);

        var remainingIds = userIds.Where(id => !result.ContainsKey(id)).ToList();
        if (remainingIds.Count == 0) return result;

        var freeClaims = await _dbContext.AuditLogs.AsNoTracking()
            .Where(a => a.UserId != null
                        && remainingIds.Contains(a.UserId.Value)
                        && a.Action == StudioPlanAudit.FreePlanClaimed)
            .OrderByDescending(a => a.CreatedAt)
            .Select(a => new { UserId = a.UserId!.Value, a.EntityId })
            .ToListAsync(ct);

        var claimedPlanIds = freeClaims
            .Select(c => Guid.TryParse(c.EntityId, out var pid) ? pid : (Guid?)null)
            .Where(pid => pid.HasValue)
            .Select(pid => pid!.Value)
            .Distinct()
            .ToList();

        var planNames = claimedPlanIds.Count > 0
            ? await _dbContext.StudioPlans.AsNoTracking()
                .Where(p => claimedPlanIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Name, ct)
            : new Dictionary<Guid, string>();

        foreach (var claim in freeClaims)
        {
            if (result.ContainsKey(claim.UserId)) continue;
            if (Guid.TryParse(claim.EntityId, out var pid) && planNames.TryGetValue(pid, out var name))
                result[claim.UserId] = name;
        }

        var stillMissing = remainingIds.Where(id => !result.ContainsKey(id)).ToList();
        if (stillMissing.Count > 0)
        {
            var poolOwners = await _dbContext.StudioResourcePools.AsNoTracking()
                .Where(p => stillMissing.Contains(p.OwnerId) && !p.IsDeleted)
                .Select(p => p.OwnerId)
                .Distinct()
                .ToListAsync(ct);

            foreach (var ownerId in poolOwners)
                result.TryAdd(ownerId, "Miễn phí");
        }

        return result;
    }
}

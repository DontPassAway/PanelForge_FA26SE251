using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.StudioPlans.Common;
using PanelForge.Application.Features.StudioPlans.Models;
using PanelForge.Domain.Entities.Payments;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.StudioPlans.Queries.GetAdminStudioPlans;

/// <summary>GET /api/admin/studio-plans — toàn bộ gói Studio (cả gói đã ẩn) cho Admin, kèm số lượt mua.</summary>
public sealed record GetAdminStudioPlansQuery : IRequest<Result<AdminStudioPlansDto>>;

public sealed class GetAdminStudioPlansQueryHandler : IRequestHandler<GetAdminStudioPlansQuery, Result<AdminStudioPlansDto>>
{
    private readonly IPanelForgeDbContext _db;

    public GetAdminStudioPlansQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<AdminStudioPlansDto>> Handle(GetAdminStudioPlansQuery query, CancellationToken ct)
        => Result<AdminStudioPlansDto>.Success(await LoadAsync(_db, ct));

    internal static async Task<AdminStudioPlansDto> LoadAsync(IPanelForgeDbContext db, CancellationToken ct)
    {
        var purchases = await db.PaymentTransactions.AsNoTracking()
            .Where(t => !t.IsDeleted
                        && t.StudioPlanId != null
                        && t.Type == PaymentTransactionType.StudioPackage
                        && t.Status == PaymentTransactionStatus.Approved)
            .GroupBy(t => t.StudioPlanId!.Value)
            .Select(g => new { PlanId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.PlanId, x => x.Count, ct);

        // Lượt nhận gói Miễn phí cũ (OPS-43, ngừng cấp theo Q67) không có giao dịch Ví, chỉ nằm ở audit log.
        var claims = await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == StudioPlanAudit.FreePlanClaimed && a.EntityName == nameof(StudioPlan))
            .GroupBy(a => a.EntityId)
            .Select(g => new { PlanId = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        foreach (var claim in claims)
            if (Guid.TryParse(claim.PlanId, out var planId))
                purchases[planId] = purchases.GetValueOrDefault(planId) + claim.Count;

        var plans = await (
                from p in db.StudioPlans.AsNoTracking()
                join u in db.Users.AsNoTracking() on p.ChangedByUserId equals u.Id into changedBy
                from u in changedBy.DefaultIfEmpty()
                where !p.IsDeleted
                orderby p.Kind, p.SortOrder, p.PriceVnd
                select new { Plan = p, ChangedByName = u != null ? u.FullName : null })
            .ToListAsync(ct);

        return new AdminStudioPlansDto(
            plans.Select(x => new AdminStudioPlanDto(
                    x.Plan.Id, x.Plan.Name, x.Plan.Description, x.Plan.PriceVnd, x.Plan.StorageBytes, x.Plan.AiTokens,
                    x.Plan.IsHighlighted, x.Plan.SortOrder, x.Plan.IsActive,
                    purchases.GetValueOrDefault(x.Plan.Id),
                    x.Plan.UpdatedAt ?? x.Plan.CreatedAt, x.ChangedByName, x.Plan.Kind, x.Plan.MaxStudios))
                .ToList(),
            StudioPlan.MinPriceVnd, StudioPlan.MaxPriceVnd, StudioPlan.NameMaxLength, StudioPlan.DescriptionMaxLength,
            StudioPlan.MaxStudiosLimit);
    }
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.StudioPlans.Models;

namespace PanelForge.Application.Features.StudioPlans.Queries.GetStudioPlans;

/// <summary>GET /api/catalog/studio-plans — các gói Studio đang bán (D13), cả gói mở Studio và gói mua thêm (OPS-43, phân biệt bằng <c>kind</c>), không cần đăng nhập. Không trả gói 0đ (Q67). Rỗng = chưa bán gói nào.</summary>
public sealed record GetStudioPlansQuery : IRequest<Result<IReadOnlyList<StudioPlanDto>>>;

public sealed class GetStudioPlansQueryHandler : IRequestHandler<GetStudioPlansQuery, Result<IReadOnlyList<StudioPlanDto>>>
{
    private readonly IPanelForgeDbContext _db;

    public GetStudioPlansQueryHandler(IPanelForgeDbContext db) => _db = db;

    public async Task<Result<IReadOnlyList<StudioPlanDto>>> Handle(GetStudioPlansQuery query, CancellationToken ct)
    {
        var plans = await _db.StudioPlans.AsNoTracking()
            .Where(p => p.IsActive && !p.IsDeleted && p.PriceVnd > 0)
            .OrderBy(p => p.SortOrder).ThenBy(p => p.PriceVnd)
            .Select(p => new StudioPlanDto(
                p.Id, p.Name, p.Description, p.PriceVnd, p.StorageBytes, p.AiTokens, p.IsHighlighted, p.SortOrder, p.Kind, p.MaxStudios))
            .ToListAsync(ct);
        return Result<IReadOnlyList<StudioPlanDto>>.Success(plans);
    }
}

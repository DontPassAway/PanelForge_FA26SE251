using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;

namespace PanelForge.Application.Features.Quotas.Queries.GetAdminResources;

public sealed record AdminResourceSummaryDto(
    long StorageUsedBytes,
    long StorageEntitledBytes,
    long TokensGranted,
    long TokensUsedOrReserved,
    long TokensRemaining);

public sealed record GetAdminResourceSummaryQuery : IRequest<Result<AdminResourceSummaryDto>>;

public sealed class GetAdminResourceSummaryQueryHandler(IPanelForgeDbContext db)
    : IRequestHandler<GetAdminResourceSummaryQuery, Result<AdminResourceSummaryDto>>
{
    public async Task<Result<AdminResourceSummaryDto>> Handle(GetAdminResourceSummaryQuery query, CancellationToken ct)
    {
        var pools = await db.StudioResourcePools.AsNoTracking()
            .Where(pool => !pool.IsDeleted)
            .GroupBy(_ => 1)
            .Select(group => new
            {
                StorageEntitled = group.Sum(pool => pool.StorageBytes),
                TokensGranted = group.Sum(pool => pool.Tokens),
                TokensUsedOrReserved = group.Sum(pool => pool.UsedTokens),
                TokensRemaining = group.Sum(pool => pool.Tokens > pool.UsedTokens ? pool.Tokens - pool.UsedTokens : 0L)
            })
            .SingleOrDefaultAsync(ct);
        var storageUsed = await db.StudioWorkspaces.AsNoTracking()
            .Where(studio => !studio.IsDeleted)
            .SumAsync(studio => studio.UsedStorageBytes, ct);

        return Result<AdminResourceSummaryDto>.Success(new(
            storageUsed,
            pools?.StorageEntitled ?? 0,
            pools?.TokensGranted ?? 0,
            pools?.TokensUsedOrReserved ?? 0,
            pools?.TokensRemaining ?? 0));
    }
}
